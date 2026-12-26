using System.Security.Cryptography;
using System.Text;
using MockBank.Application.Dtos;
using MockBank.Application.Ports;
using MockBank.Domain;
using MockBank.Domain.Entities;

namespace MockBank.Application.Services;

public sealed class BankSftpBatchAndTreasuryService(
    IMockBankStore store,
    ISftpFileClient sftpClient,
    IBankPgpService pgpService,
    BankBatchFileValidator batchValidator,
    Bai2StatementBuilder bai2Builder,
    MockBankGatewayService gatewayService,
    MockBankSftpOptions sftpOptions,
    TimeProvider timeProvider)
{
    private const long DefaultOpeningBalanceMinorUnits = 50_000_000L; // $500,000.00 simulated treasury account

    public async Task<SftpPollSummary> PollAndProcessAllAsync(CancellationToken ct = default)
    {
        var notes = new List<string>();
        var nachaCount = await PollNachaBatchesAsync(notes, ct);
        var vcardCount = await PollVirtualCardBatchesAsync(notes, ct);
        var ppIssuesCount = await PollPositivePayIssuesAsync(notes, ct);
        var ppDecisionsCount = await PollPositivePayDecisionsAsync(notes, ct);

        return new SftpPollSummary(nachaCount, vcardCount, ppIssuesCount, ppDecisionsCount, notes);
    }

    private async Task<int> PollNachaBatchesAsync(List<string> notes, CancellationToken ct)
    {
        var files = await sftpClient.ListFilesAsync(sftpOptions.NachaInboundDir, ".pgp", ct);
        var processed = 0;

        foreach (var path in files)
        {
            var nowUtc = timeProvider.GetUtcNow();
            var inbound = await sftpClient.DownloadAndArchiveWithChecksumAsync(
                path,
                $"{sftpOptions.BankArchiveDir}/nacha",
                ct);

            var cipherSha = Convert.ToHexStringLower(SHA256.HashData(inbound.CiphertextBytes));
            var fallbackBatchId = ExtractBatchIdFromFileName(inbound.FileName);

            if (!string.IsNullOrWhiteSpace(inbound.ExpectedSha256Hex) &&
                !string.Equals(inbound.ExpectedSha256Hex, cipherSha, StringComparison.OrdinalIgnoreCase))
            {
                await WriteAckAsync(fallbackBatchId, "REJECTED_SYNTAX", "SHA-256 sidecar checksum mismatch.", ct);
                notes.Add($"NACHA {inbound.FileName}: REJECTED_SYNTAX (checksum mismatch).");
                processed++;
                continue;
            }

            byte[] plainBytes;
            try
            {
                plainBytes = await pgpService.DecryptAndVerifyPlatformFileAsync(inbound.CiphertextBytes, ct);
            }
            catch (Exception ex)
            {
                await WriteAckAsync(fallbackBatchId, "REJECTED_SYNTAX", $"OpenPGP decryption/signature failure: {ex.Message}", ct);
                notes.Add($"NACHA {inbound.FileName}: REJECTED_SYNTAX (PGP error).");
                processed++;
                continue;
            }

            var plainSha = Convert.ToHexStringLower(SHA256.HashData(plainBytes));
            var plainText = Encoding.ASCII.GetString(plainBytes);
            var validation = batchValidator.ValidateNacha(plainText, fallbackBatchId);

            if (await store.BatchExistsAsync(validation.BatchId, plainSha, ct))
            {
                notes.Add($"NACHA {validation.BatchId}: duplicate file skipped.");
                continue;
            }

            if (!validation.IsValid)
            {
                var failedBatch = InboundBatchRecord.Create(
                    validation.BatchId,
                    "NACHA_ACH",
                    inbound.FileName,
                    plainSha,
                    cipherSha,
                    "REJECTED_SYNTAX",
                    validation.ErrorDetail,
                    validation.ComputedEntryHash,
                    validation.TotalCreditMinorUnits + validation.TotalDebitMinorUnits,
                    "USD",
                    nowUtc);
                await store.AddInboundBatchAsync(failedBatch, ct);
                await store.SaveChangesAsync(ct);

                await WriteAckAsync(validation.BatchId, "REJECTED_SYNTAX", validation.ErrorDetail ?? "NACHA validation failed.", ct);
                notes.Add($"NACHA {validation.BatchId}: REJECTED_SYNTAX ({validation.ErrorDetail}).");
                processed++;
                continue;
            }

            var (mode, feeVariance, _) = await gatewayService.ResolveBehaviorAsync("SFTP_NACHA", null, ct);

            var batch = InboundBatchRecord.Create(
                validation.BatchId,
                "NACHA_ACH",
                inbound.FileName,
                plainSha,
                cipherSha,
                "ACCEPTED",
                $"Validated {validation.Entries.Count} entries (EntryHash={validation.ComputedEntryHash}).",
                validation.ComputedEntryHash,
                validation.TotalCreditMinorUnits + validation.TotalDebitMinorUnits,
                "USD",
                nowUtc);

            var returnLines = new List<string>();
            var failIndex = mode == MockBehaviorMode.PARTIAL_BATCH_FAIL ? validation.Entries.Count - 1 : -1;

            for (var i = 0; i < validation.Entries.Count; i++)
            {
                var entry = validation.Entries[i];
                var custRef = BankBatchFileValidator.ExtractIdempotencyKeyFromAddenda(entry.AddendaText, entry.TraceNumber);

                string? retCode = null;
                if (mode == MockBehaviorMode.ACH_R01_NSF)
                {
                    retCode = "R01";
                }
                else if (i == failIndex)
                {
                    retCode = "R02";
                }
                else if (entry.IdentificationNumber.Contains("R29", StringComparison.OrdinalIgnoreCase))
                {
                    retCode = "R29";
                }

                if (retCode is not null)
                {
                    batch.AddItem(
                        entry.TraceNumber,
                        custRef,
                        entry.PayeeName,
                        entry.AmountMinorUnits,
                        $"RETURNED_{retCode}",
                        retCode,
                        0L,
                        $"Simulated NACHA {retCode} return for trace {entry.TraceNumber}.");

                    // Strict 94-byte NACHA Return Addenda Record Type '799'
                    var trace15 = entry.TraceNumber.PadRight(15)[..15];
                    var rec799 = $"799{retCode}{trace15}{nowUtc:yyMMdd}{new string(' ', 67)}";
                    returnLines.Add(rec799);
                }
                else
                {
                    var delta = mode == MockBehaviorMode.FEE_VARIANCE ? feeVariance : 0L;
                    batch.AddItem(
                        entry.TraceNumber,
                        custRef,
                        entry.PayeeName,
                        entry.AmountMinorUnits,
                        "SETTLED",
                        null,
                        delta,
                        delta > 0 ? $"Settled with +{delta} minor-unit correspondent fee." : "Cleared via FedACH.");
                }
            }

            await store.AddInboundBatchAsync(batch, ct);
            await store.SaveChangesAsync(ct);

            await WriteAckAsync(
                validation.BatchId,
                "ACCEPTED",
                $"ODFI accepted {validation.Entries.Count} entries (EntryHash={validation.ComputedEntryHash}).",
                ct);

            if (returnLines.Count > 0)
            {
                var returnText = string.Join('\n', returnLines) + "\n";
                var encRet = await pgpService.EncryptAndSignForPlatformAsync(
                    $"BANK_RET_{validation.BatchId}_{nowUtc:yyyyMMddHHmmss}.ach",
                    Encoding.ASCII.GetBytes(returnText),
                    ct);
                await sftpClient.UploadAtomicWithChecksumAsync(sftpOptions.NachaReturnsOutboundDir, encRet, ct);
            }

            notes.Add($"NACHA {validation.BatchId}: ACCEPTED ({validation.Entries.Count} items, {returnLines.Count} returns).");
            processed++;
        }

        return processed;
    }

    private async Task<int> PollVirtualCardBatchesAsync(List<string> notes, CancellationToken ct)
    {
        var files = await sftpClient.ListFilesAsync(sftpOptions.VirtualCardInboundDir, ".pgp", ct);
        var processed = 0;

        foreach (var path in files)
        {
            var nowUtc = timeProvider.GetUtcNow();
            var inbound = await sftpClient.DownloadAndArchiveWithChecksumAsync(
                path,
                $"{sftpOptions.BankArchiveDir}/vcard",
                ct);

            var cipherSha = Convert.ToHexStringLower(SHA256.HashData(inbound.CiphertextBytes));
            var plainBytes = await pgpService.DecryptAndVerifyPlatformFileAsync(inbound.CiphertextBytes, ct);
            var plainSha = Convert.ToHexStringLower(SHA256.HashData(plainBytes));
            var plainText = Encoding.UTF8.GetString(plainBytes);
            var fallbackBatchId = ExtractBatchIdFromFileName(inbound.FileName);
            var validation = batchValidator.ValidateVirtualCardBatch(plainText, fallbackBatchId);

            if (await store.BatchExistsAsync(validation.BatchId, plainSha, ct))
            {
                continue;
            }

            var (mode, feeVariance, _) = await gatewayService.ResolveBehaviorAsync("SFTP_VCARD", null, ct);

            var batch = InboundBatchRecord.Create(
                validation.BatchId,
                "VIRTUAL_CARD",
                inbound.FileName,
                plainSha,
                cipherSha,
                validation.IsValid ? "ACCEPTED" : "REJECTED_SYNTAX",
                validation.ErrorDetail ?? $"Validated {validation.Entries.Count} virtual card items.",
                null,
                validation.ControlTotalMinorUnits,
                validation.Currency,
                nowUtc);

            var settlementLines = new List<string>();
            if (validation.IsValid)
            {
                var failIndex = mode == MockBehaviorMode.PARTIAL_BATCH_FAIL ? validation.Entries.Count - 1 : -1;
                for (var i = 0; i < validation.Entries.Count; i++)
                {
                    var item = validation.Entries[i];
                    if (i == failIndex)
                    {
                        batch.AddItem(item.IdempotencyKey, item.IdempotencyKey, item.PayeeVendorId, item.ExactCapMinorUnits, "DECLINED", "VCARD_DECLINED", 0L, "Merchant authorization mismatch.");
                        settlementLines.Add($"S|{item.IdempotencyKey}|DECLINED|0|Merchant authorization mismatch (PARTIAL_BATCH_FAIL).");
                    }
                    else
                    {
                        var delta = mode == MockBehaviorMode.FEE_VARIANCE ? feeVariance : 0L;
                        var settledAmt = checked(item.ExactCapMinorUnits + delta);
                        batch.AddItem(item.IdempotencyKey, item.IdempotencyKey, item.PayeeVendorId, item.ExactCapMinorUnits, "SETTLED", null, delta, "Virtual card cleared.");
                        settlementLines.Add($"S|{item.IdempotencyKey}|CLEARED|{settledAmt}|Virtual card cleared by issuing bank.");
                    }
                }
            }

            await store.AddInboundBatchAsync(batch, ct);
            await store.SaveChangesAsync(ct);

            if (settlementLines.Count > 0)
            {
                var psv = string.Join('\n', settlementLines) + "\n";
                var encSet = await pgpService.EncryptAndSignForPlatformAsync(
                    $"VCARD_SET_{validation.BatchId}_{nowUtc:yyyyMMddHHmmss}.psv",
                    Encoding.UTF8.GetBytes(psv),
                    ct);
                await sftpClient.UploadAtomicWithChecksumAsync(sftpOptions.VirtualCardSettlementOutboundDir, encSet, ct);
            }

            notes.Add($"VCARD {validation.BatchId}: {batch.ValidationStatus} ({validation.Entries.Count} items).");
            processed++;
        }

        return processed;
    }

    private async Task<int> PollPositivePayIssuesAsync(List<string> notes, CancellationToken ct)
    {
        var files = await sftpClient.ListFilesAsync(sftpOptions.PositivePayIssuesInboundDir, ".pgp", ct);
        var processed = 0;

        foreach (var path in files)
        {
            var nowUtc = timeProvider.GetUtcNow();
            var inbound = await sftpClient.DownloadAndArchiveWithChecksumAsync(
                path,
                $"{sftpOptions.BankArchiveDir}/positive-pay-issues",
                ct);

            var plainBytes = await pgpService.DecryptAndVerifyPlatformFileAsync(inbound.CiphertextBytes, ct);
            var text = Encoding.UTF8.GetString(plainBytes);
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var batchId = lines.FirstOrDefault(l => l.StartsWith("H|", StringComparison.Ordinal))?.Split('|').ElementAtOrDefault(1)
                ?? ExtractBatchIdFromFileName(inbound.FileName);

            var count = 0;
            foreach (var line in lines.Where(l => l.StartsWith("I|", StringComparison.Ordinal)))
            {
                // Format: I|<kind>|<acctMasked>|<serial>|<action>|<yyyy-MM-dd>|<amountMinor>|<ccy>|<payee>|<refKey>
                var parts = line.Split('|');
                if (parts.Length < 10)
                {
                    continue;
                }

                var issue = PositivePayAuthorizedIssue.Create(
                    batchId,
                    parts[1].Trim(),
                    parts[2].Trim(),
                    parts[3].Trim(),
                    parts[4].Trim(),
                    DateOnly.Parse(parts[5].Trim()),
                    long.Parse(parts[6].Trim()),
                    parts[7].Trim(),
                    parts[8].Trim(),
                    parts[9].Trim(),
                    nowUtc);

                await store.AddPositivePayIssueAsync(issue, ct);
                count++;
            }

            if (count > 0)
            {
                await store.SaveChangesAsync(ct);
            }

            notes.Add($"PositivePay Issues {batchId}: ingested {count} authorized item(s).");
            processed++;
        }

        return processed;
    }

    private async Task<int> PollPositivePayDecisionsAsync(List<string> notes, CancellationToken ct)
    {
        var files = await sftpClient.ListFilesAsync(sftpOptions.PositivePayDecisionsInboundDir, ".pgp", ct);
        var processed = 0;

        foreach (var path in files)
        {
            var nowUtc = timeProvider.GetUtcNow();
            var inbound = await sftpClient.DownloadAndArchiveWithChecksumAsync(
                path,
                $"{sftpOptions.BankArchiveDir}/positive-pay-decisions",
                ct);

            var plainBytes = await pgpService.DecryptAndVerifyPlatformFileAsync(inbound.CiphertextBytes, ct);
            var text = Encoding.UTF8.GetString(plainBytes);
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var applied = 0;
            foreach (var line in lines.Where(l => l.StartsWith("DEC|", StringComparison.Ordinal)))
            {
                // Format: DEC|<bankItemRef>|<kind>|<serial>|<amountMinor>|<ccy>|<PAY|RETURN>|<actorId>|<notes>
                var parts = line.Split('|');
                if (parts.Length < 9)
                {
                    continue;
                }

                var bankRef = parts[1].Trim();
                var exRecord = await store.FindPositivePayExceptionByBankRefAsync(bankRef, ct);
                if (exRecord is not null)
                {
                    exRecord.ApplyDecision(parts[6].Trim(), parts[7].Trim(), parts[8].Trim(), nowUtc);
                    applied++;
                }
            }

            if (applied > 0)
            {
                await store.SaveChangesAsync(ct);
            }

            notes.Add($"PositivePay Decisions ({inbound.FileName}): honored {applied} PAY/RETURN decision(s).");
            processed++;
        }

        return processed;
    }

    public async Task<PositivePaySimulatedExceptionDto> TriggerPositivePayExceptionAsync(
        TriggerPositivePayExceptionRequest request,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var matchingIssue = await store.FindPositivePayIssueBySerialAsync(request.SerialOrCompanyId.Trim(), ct);

        var presentedAmount = request.PresentedAmountMinorUnits
            ?? (matchingIssue is not null ? checked(matchingIssue.AuthorizedAmountMinorUnits + 5_000L) : 125_000L);
        var presentedPayee = !string.IsNullOrWhiteSpace(request.PresentedPayeeName)
            ? request.PresentedPayeeName.Trim()
            : "Unrecognized Third Party LLC";
        var bankRef = !string.IsNullOrWhiteSpace(request.BankItemReference)
            ? request.BankItemReference.Trim()
            : $"PP-BANK-{nowUtc:yyyyMMddHHmmss}-{Guid.CreateVersion7():N}"[..24];
        var cutoffUtc = nowUtc.AddMinutes(Math.Max(1, request.CutoffMinutesFromNow));

        var exRecord = PositivePaySimulatedException.Create(
            bankRef,
            request.InstrumentKind,
            request.SerialOrCompanyId,
            presentedPayee,
            presentedAmount,
            request.Currency,
            request.MismatchReason,
            cutoffUtc,
            nowUtc);

        await store.AddPositivePayExceptionAsync(exRecord, ct);
        await store.SaveChangesAsync(ct);

        var line = $"E|{exRecord.BankItemReference}|{exRecord.InstrumentKind}|{exRecord.PresentedSerialOrCompanyId}|{exRecord.PresentedPayeeName}|{exRecord.PresentedAmountMinorUnits}|{exRecord.Currency}|{exRecord.MismatchReason}|{exRecord.CutoffAtUtc:O}\n";
        var encrypted = await pgpService.EncryptAndSignForPlatformAsync(
            $"PPAY_EXC_{nowUtc:yyyyMMddHHmmssfff}.txt",
            Encoding.UTF8.GetBytes(line),
            ct);
        await sftpClient.UploadAtomicWithChecksumAsync(sftpOptions.PositivePayExceptionsOutboundDir, encrypted, ct);

        return new PositivePaySimulatedExceptionDto(
            exRecord.Id,
            exRecord.BankItemReference,
            exRecord.InstrumentKind,
            exRecord.PresentedSerialOrCompanyId,
            exRecord.PresentedPayeeName,
            exRecord.PresentedAmountMinorUnits,
            exRecord.Currency,
            exRecord.MismatchReason,
            exRecord.CutoffAtUtc,
            exRecord.Status,
            encrypted.FileName);
    }

    public async Task<GenerateBai2Result> GenerateAndDropBai2StatementAsync(
        GenerateBai2Request request,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var asOfDate = request.AsOfDate ?? DateOnly.FromDateTime(nowUtc.UtcDateTime);

        var latest = await store.GetLatestBai2StatementAsync(ct);
        var openingLedger = latest?.ClosingLedgerMinorUnits ?? DefaultOpeningBalanceMinorUnits;

        var charges = await store.ListUnreportedCapturedChargesAsync(ct);
        var achTransfers = await store.ListUnreportedSettledAchTransfersAsync(ct);
        var batchItems = await store.ListUnreportedSettledBatchItemsAsync(ct);
        var paidPositivePay = await store.ListUnreportedPaidPositivePayExceptionsAsync(ct);

        var (bai2Mode, defaultVariance, _) = await gatewayService.ResolveBehaviorAsync("BAI2", null, ct);
        var txLines = new List<Bai2LineInput>();
        var seq = 1;

        foreach (var ch in charges)
        {
            var netMinor = checked(ch.CapturedAmountMinorUnits - ch.RefundedAmountMinorUnits);
            if (netMinor <= 0)
            {
                ch.MarkReportedInBai2(nowUtc);
                continue;
            }

            txLines.Add(new Bai2LineInput(
                TypeCode: "165",
                IsCredit: true,
                AmountMinorUnits: netMinor,
                BankReference: $"BKCH{nowUtc:HHmmss}{seq++:D3}",
                CustomerReference: ch.IdempotencyKey,
                RemittanceText: $"CARD SETTLEMENT {ch.ExternalChargeId}",
                ContinuationText: $"PROCESSOR_FEE={ch.ProcessorFeeMinorUnits}"));
            ch.MarkReportedInBai2(nowUtc);
        }

        foreach (var ach in achTransfers)
        {
            var isCredit = ach.Direction == "DEBIT"; // Inbound collection debit from customer = credit to platform bank account
            var delta = ResolveOptionalVariance(ach.IdempotencyKey, bai2Mode, defaultVariance, request);
            var amt = checked(ach.AmountMinorUnits + delta);
            txLines.Add(new Bai2LineInput(
                TypeCode: isCredit ? "165" : "455",
                IsCredit: isCredit,
                AmountMinorUnits: amt,
                BankReference: $"BKACH{nowUtc:HHmmss}{seq++:D3}",
                CustomerReference: ach.IdempotencyKey,
                RemittanceText: $"{ach.SecCode} ACH {(isCredit ? "COLLECTION" : "DISBURSEMENT")}",
                ContinuationText: $"TRACE={ach.TraceNumber}"));
            ach.MarkReportedInBai2(nowUtc);
        }

        foreach (var item in batchItems)
        {
            var extraDelta = ResolveOptionalVariance(item.CustomerReference, bai2Mode, defaultVariance, request);
            var amt = checked(item.SettledAmountMinorUnits + extraDelta);
            txLines.Add(new Bai2LineInput(
                TypeCode: "455",
                IsCredit: false,
                AmountMinorUnits: amt,
                BankReference: $"BKBAT{nowUtc:HHmmss}{seq++:D3}",
                CustomerReference: item.CustomerReference,
                RemittanceText: $"SFTP BATCH {item.PayeeName}",
                ContinuationText: $"TRACE={item.TraceOrReference}"));
            item.MarkReportedInBai2();
        }

        foreach (var pp in paidPositivePay)
        {
            txLines.Add(new Bai2LineInput(
                TypeCode: "475",
                IsCredit: false,
                AmountMinorUnits: pp.PresentedAmountMinorUnits,
                BankReference: $"BKPP{nowUtc:HHmmss}{seq++:D3}",
                CustomerReference: pp.BankItemReference,
                RemittanceText: $"POSITIVE PAY HONORED {pp.PresentedPayeeName}",
                ContinuationText: $"SERIAL={pp.PresentedSerialOrCompanyId}"));
            pp.MarkReportedInBai2();
        }

        if (request.UnmatchedBankFeeMinorUnits is > 0)
        {
            txLines.Add(new Bai2LineInput(
                TypeCode: "699",
                IsCredit: false,
                AmountMinorUnits: request.UnmatchedBankFeeMinorUnits.Value,
                BankReference: $"BKFEE{nowUtc:HHmmss}{seq++:D3}",
                CustomerReference: "NONEREF",
                RemittanceText: "MONTHLY ACCOUNT ANALYSIS CHARGE"));
        }

        var built = bai2Builder.Build(asOfDate, openingLedger, "USD", txLines, nowUtc);
        var entity = Bai2GeneratedStatement.Create(
            built.FileId,
            built.FileName,
            built.AsOfDate,
            built.OpeningLedgerMinorUnits,
            built.ClosingLedgerMinorUnits,
            built.TotalCreditsMinorUnits,
            built.TotalDebitsMinorUnits,
            built.FileControlTotalMinorUnits,
            built.TransactionCount,
            built.PhysicalRecordCount,
            built.Currency,
            built.FileSha256,
            built.RawBai2Content,
            nowUtc);

        await store.AddBai2StatementAsync(entity, ct);
        await store.SaveChangesAsync(ct);

        var droppedToSftp = false;
        if (request.DropToSftp)
        {
            var encrypted = await pgpService.EncryptAndSignForPlatformAsync(
                built.FileName,
                Encoding.ASCII.GetBytes(built.RawBai2Content),
                ct);
            await sftpClient.UploadAtomicWithChecksumAsync(sftpOptions.Bai2OutboundDir, encrypted, ct);
            droppedToSftp = true;
        }

        return new GenerateBai2Result(
            entity.Id,
            built.FileId,
            built.FileName,
            built.AsOfDate,
            built.OpeningLedgerMinorUnits,
            built.ClosingLedgerMinorUnits,
            built.TotalCreditsMinorUnits,
            built.TotalDebitsMinorUnits,
            built.FileControlTotalMinorUnits,
            built.TransactionCount,
            built.PhysicalRecordCount,
            built.FileSha256,
            droppedToSftp,
            built.RawBai2Content);
    }

    private async Task WriteAckAsync(string batchNumber, string status, string detail, CancellationToken ct)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var ackLine = $"ACK|{batchNumber}|{status}|{detail.Replace('|', ' ')}\n";
        var enc = await pgpService.EncryptAndSignForPlatformAsync(
            $"BANK_ACK_{batchNumber}_{nowUtc:yyyyMMddHHmmss}.txt",
            Encoding.UTF8.GetBytes(ackLine),
            ct);
        await sftpClient.UploadAtomicWithChecksumAsync(sftpOptions.NachaAckOutboundDir, enc, ct);
    }

    private static long ResolveOptionalVariance(
        string customerRef,
        MockBehaviorMode bai2Mode,
        long defaultVariance,
        GenerateBai2Request request)
    {
        if (!string.IsNullOrWhiteSpace(request.FeeVarianceCustomerRef) &&
            string.Equals(request.FeeVarianceCustomerRef.Trim(), customerRef, StringComparison.OrdinalIgnoreCase))
        {
            return Math.Max(0L, request.FeeVarianceDeltaMinorUnits ?? defaultVariance);
        }

        return bai2Mode == MockBehaviorMode.FEE_VARIANCE ? defaultVariance : 0L;
    }

    private static string ExtractBatchIdFromFileName(string fileName)
    {
        // Strip .pgp, then .ach / .psv / .ppay / .dec / .txt
        var name = fileName;
        if (name.EndsWith(".pgp", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}
