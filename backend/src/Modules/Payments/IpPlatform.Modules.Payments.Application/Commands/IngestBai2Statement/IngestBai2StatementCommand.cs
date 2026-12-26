using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.Services;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.IngestBai2Statement;

public sealed record IngestBai2StatementCommand(
    string? RawBai2Content,
    bool PollSftp = false) : IRequest<Bai2IngestResultDto>;

public sealed class IngestBai2StatementCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    IBai2StatementParser bai2Parser,
    IBai2StatementRepository statementRepository,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository ptoTransactionRepository,
    IPaymentInstructionRepository instructionRepository,
    IDisbursementBatchRepository batchRepository,
    ICashReconciliationRepository matchRepository,
    ISuspenseLedgerRepository suspenseRepository,
    IBankSftpTransport sftpTransport,
    IPgpCryptoService pgpCryptoService,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<IngestBai2StatementCommand, Bai2IngestResultDto>
{
    public async Task<Bai2IngestResultDto> Handle(IngestBai2StatementCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Ingesting BAI2 bank statements requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        var payloads = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.RawBai2Content))
        {
            payloads.Add(request.RawBai2Content);
        }

        if (request.PollSftp || payloads.Count == 0)
        {
            var files = await sftpTransport.ListInboundFilesAsync("inbound/bai2", ".pgp", ct);
            foreach (var filePath in files)
            {
                var cipher = await sftpTransport.DownloadAndArchiveAsync(filePath, "archive/bai2", ct);
                var plain = await pgpCryptoService.DecryptAndVerifySignatureAsync(cipher, "bank-sender", ct);
                payloads.Add(Encoding.UTF8.GetString(plain));
            }
        }

        var nowUtc = timeProvider.GetUtcNow();
        var filesProcessed = 0;
        var duplicatesSkipped = 0;
        var allMatches = new List<CashReconciliationMatch>();
        var allSuspense = new List<SuspenseLedgerEntry>();
        var upgradedOrders = 0;
        var varianceLinesBooked = 0;

        foreach (var rawBai2 in payloads)
        {
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawBai2)));
            Bai2StatementFile statement;
            try
            {
                statement = bai2Parser.ParseAndValidate(tenantId, rawBai2, sha256, nowUtc);
            }
            catch (DomainException ex) when (ex.Code == "BAI2_CONTROL_TOTAL_MISMATCH")
            {
                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    Guid.CreateVersion7(),
                    PtoTransactionId: null,
                    Channel: "BAI2_SFTP",
                    Category: "BAI2_CORRUPT_CONTROL_TOTAL",
                    DueDate: DateOnly.FromDateTime(nowUtc.UtcDateTime.AddDays(1)),
                    Summary: "CRITICAL: BAI2 statement failed fail-closed trailer control-total validation",
                    Detail: ex.Message), ct);
                throw;
            }

            if (await statementRepository.ExistsBySha256OrFileIdAsync(tenantId, statement.FileSha256, statement.SenderId, statement.FileId, ct))
            {
                duplicatesSkipped++;
                continue;
            }

            filesProcessed++;
            await statementRepository.AddAsync(statement, ct);

            // Gather Leg 1 + Leg 3 candidates for this tenant
            var candidates = await BuildObligationCandidatesAsync(tenantId, ct);
            var outcome = ThreeWayCashReconciliationEngine.Reconcile(
                tenantId,
                statement.Lines.ToList(),
                candidates,
                nowUtc);

            foreach (var match in outcome.Matches)
            {
                await matchRepository.AddAsync(match, ct);
                allMatches.Add(match);
                varianceLinesBooked += match.VarianceLines.Count;
            }

            foreach (var orderId in outcome.ReconciledRenewalOrderIds)
            {
                var order = await orderRepository.GetByIdAsync(orderId, tenantId, ct);
                if (order is not null &&
                    order.Status == RenewalOrderStatus.CONFIRMED_PAID &&
                    order.ConfirmedReceiptDocumentId.HasValue)
                {
                    order.MarkCashReconciled(nowUtc);
                    upgradedOrders++;
                }
            }

            foreach (var (orderId, reason) in outcome.VarianceExceptionOrders)
            {
                var order = await orderRepository.GetByIdAsync(orderId, tenantId, ct);
                order?.MarkCashVarianceException(reason, nowUtc);
            }

            foreach (var susp in outcome.SuspenseEntries)
            {
                var category = susp.SuspenseType == SuspenseEntryType.SUSPENSE_VARIANCE_HOLD
                    ? "CASH_SETTLEMENT_VARIANCE"
                    : "UNMATCHED_BANK_CASH";

                var ticket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    susp.Bai2LineId,
                    PtoTransactionId: null,
                    Channel: "BAI2_SFTP",
                    Category: category,
                    DueDate: DateOnly.FromDateTime(nowUtc.UtcDateTime.AddDays(5)),
                    Summary: $"{susp.SuspenseType}: {susp.Amount}",
                    Detail: susp.Reason), ct);

                susp.AttachTicket(ticket.Id);
                await suspenseRepository.AddAsync(susp, ct);
                allSuspense.Add(susp);
            }
        }

        if (filesProcessed > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new Bai2IngestResultDto(
            filesProcessed,
            duplicatesSkipped,
            allMatches.Count,
            upgradedOrders,
            varianceLinesBooked,
            allSuspense.Count,
            allMatches.Select(m => m.ToDto()).ToList(),
            allSuspense.Select(s => s.ToDto()).ToList());
    }

    private async Task<List<ReconciliationObligationCandidate>> BuildObligationCandidatesAsync(
        Guid tenantId,
        CancellationToken ct)
    {
        var candidates = new List<ReconciliationObligationCandidate>();
        var orders = await orderRepository.ListByTenantAsync(tenantId, ct);
        var orderIds = orders.Select(o => o.Id).ToList();
        var txs = orderIds.Count > 0
            ? await ptoTransactionRepository.ListByOrderIdsAsync(tenantId, orderIds, ct)
            : [];
        var txByOrder = txs.GroupBy(t => t.RenewalOrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.AttemptNumber).First());

        var batches = await batchRepository.ListByTenantAsync(tenantId, ct);
        var batchByOrder = batches
            .SelectMany(b => b.Items.Select(i => (i.RenewalOrderId, b.BatchNumber, i.TraceNumber, i.IdempotencyKey)))
            .GroupBy(x => x.RenewalOrderId)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var order in orders.Where(o => o.CashReconciliationStatus != CashReconciliationStatus.CASH_RECONCILED))
        {
            var disbursementMinor = order.ActualPtoFeeOrQuoted.AmountMinorUnits + order.ActualAgentFeeOrQuoted.AmountMinorUnits;
            var referenceKey = txByOrder.TryGetValue(order.Id, out var tx)
                ? tx.IdempotencyKey.Value
                : batchByOrder.TryGetValue(order.Id, out var bItem)
                    ? bItem.IdempotencyKey
                    : $"{order.Id:N}:1";
            var batchNumber = batchByOrder.TryGetValue(order.Id, out var bi) ? bi.BatchNumber : null;

            candidates.Add(new ReconciliationObligationCandidate(
                order.Id,
                PaymentInstructionId: null,
                order.ConfirmedReceiptDocumentId,
                referenceKey,
                batchNumber,
                disbursementMinor,
                order.QuotedPtoFee.Currency));
        }

        var instructions = await instructionRepository.ListByTenantAsync(tenantId, ct);
        foreach (var pi in instructions)
        {
            var latestKey = pi.Attempts.OrderByDescending(a => a.OccurredAtUtc).FirstOrDefault()?.IdempotencyKey.Value;
            if (!string.IsNullOrWhiteSpace(latestKey))
            {
                candidates.Add(new ReconciliationObligationCandidate(
                    pi.RenewalOrderId,
                    pi.Id,
                    ReceiptDocumentId: null,
                    latestKey,
                    BatchNumber: null,
                    pi.Amount.AmountMinorUnits,
                    pi.Amount.Currency));
            }
        }

        return candidates;
    }
}
