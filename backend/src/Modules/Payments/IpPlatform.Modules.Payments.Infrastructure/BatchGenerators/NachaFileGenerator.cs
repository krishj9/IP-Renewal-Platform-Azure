using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;

/// <summary>
/// Strict fixed-width 94-character ASCII NACHA file generator supporting B2B CCD and CTX
/// (multi-addenda) batches with exact Entry Hash wrapping and Blocking Factor 10 padding.
/// </summary>
public sealed class NachaFileGenerator : IBatchFileGenerator<NachaEntryInstruction>
{
    public const int RecordWidth = 94;
    public const int BlockingFactor = 10;
    public const string DefaultImmediateDest = " 021000021"; // 1 space + 9-digit ODFI ABA
    public const string DefaultImmediateOrigin = "1999999999"; // 1 + 9-digit Tax ID
    public const string DefaultOdfi8 = "02100002";

    public GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<NachaEntryInstruction> instructions)
    {
        if (instructions.Count == 0)
        {
            throw new DomainException("EMPTY_NACHA_BATCH", "At least one NACHA instruction is required.");
        }

        var secCode = AchSecCode.Create(instructions[0].SecCode).Value;
        var modifier = FileIdModifier.Create(fileIdModifier).Value;
        var currency = instructions[0].Amount.Currency;
        var lines = new List<string>(instructions.Count * 3 + 10);

        // Record Type 1 — File Header (94 chars)
        var fileHeader = new StringBuilder(RecordWidth)
            .Append("101")
            .Append(DefaultImmediateDest)
            .Append(DefaultImmediateOrigin)
            .Append(generatedAtUtc.ToString("yyMMdd"))
            .Append(generatedAtUtc.ToString("HHmm"))
            .Append(modifier)
            .Append("094101")
            .Append(PadRightTrunc("JPMORGAN CHASE BANK", 23))
            .Append(PadRightTrunc("IP PLATFORM TREASURY", 23))
            .Append(PadRightTrunc(batchId, 8))
            .ToString();
        lines.Add(EnsureWidth94(fileHeader, "1"));

        // Record Type 5 — Batch Header (Service Class 220 = Credits Only)
        var effectiveDate = generatedAtUtc.AddDays(2);
        var batchHeader = new StringBuilder(RecordWidth)
            .Append("5220")
            .Append(PadRightTrunc("IP PLATFORM TREA", 16))
            .Append(PadRightTrunc("B2B PTO DISBURSE", 20))
            .Append(DefaultImmediateOrigin)
            .Append(PadRightTrunc(secCode, 3))
            .Append(PadRightTrunc("IP RENEWAL", 10))
            .Append(generatedAtUtc.ToString("yyMMdd"))
            .Append(effectiveDate.ToString("yyMMdd"))
            .Append("   ")
            .Append('1')
            .Append(DefaultOdfi8)
            .Append("0000001")
            .ToString();
        lines.Add(EnsureWidth94(batchHeader, "5"));

        var rdfiPrefixes = new List<string>(instructions.Count);
        long totalCreditMinorUnits = 0;
        var entryAndAddendaCount = 0;

        foreach (var entry in instructions)
        {
            var routing = entry.ReceivingDfiRouting9Digits.Trim();
            if (routing.Length != 9 || !routing.All(char.IsAsciiDigit))
            {
                throw new DomainException("INVALID_RDFI_ROUTING", $"Receiving DFI routing '{routing}' must be 9 digits.");
            }

            var rdfi8 = routing[..8];
            var checkDigit = routing[8];
            rdfiPrefixes.Add(rdfi8);

            var trace = NachaTraceNumber.FromExisting(entry.TraceNumber);
            var addenda = entry.AddendaLines ?? [];
            if (secCode == "CCD" && addenda.Count > 1)
            {
                throw new DomainException("CCD_MAX_ONE_ADDENDA", "NACHA CCD entries permit at most 1 Addenda record.");
            }

            var addendaIndicator = addenda.Count > 0 ? '1' : '0';
            var amount10 = entry.Amount.AmountMinorUnits.ToString("D10");
            if (amount10.Length > 10)
            {
                throw new DomainException("NACHA_AMOUNT_OVERFLOW", "Single NACHA entry exceeds 10-digit minor-unit ceiling.");
            }

            totalCreditMinorUnits = checked(totalCreditMinorUnits + entry.Amount.AmountMinorUnits);

            // For CTX, positions 55-58 carry the 4-digit addenda count + 16-char receiving company name + 2 spaces.
            var receiverNameField = secCode == "CTX"
                ? $"{addenda.Count:D4}{PadRightTrunc(entry.ReceivingCompanyName, 16)}  "
                : PadRightTrunc(entry.ReceivingCompanyName, 22);

            // Record Type 6 — Entry Detail (Transaction Code 22 = Automated Checking Credit)
            var entryDetail = new StringBuilder(RecordWidth)
                .Append("622")
                .Append(rdfi8)
                .Append(checkDigit)
                .Append(PadRightTrunc(entry.ReceivingAccountNumber, 17))
                .Append(amount10)
                .Append(PadRightTrunc(entry.IdentificationNumber, 15))
                .Append(receiverNameField)
                .Append("  ")
                .Append(addendaIndicator)
                .Append(trace.Value)
                .ToString();
            lines.Add(EnsureWidth94(entryDetail, "6"));
            entryAndAddendaCount++;

            // Record Type 7 — Addenda ('05' Payment Related Info)
            for (var a = 0; a < addenda.Count; a++)
            {
                var addendaRecord = new StringBuilder(RecordWidth)
                    .Append("705")
                    .Append(PadRightTrunc(addenda[a], 80))
                    .Append((a + 1).ToString("D4"))
                    .Append(trace.SequenceLast7)
                    .ToString();
                lines.Add(EnsureWidth94(addendaRecord, "7"));
                entryAndAddendaCount++;
            }
        }

        var entryHash = NachaEntryHash.Compute(rdfiPrefixes).Value;

        // Record Type 8 — Batch Control
        var batchControl = new StringBuilder(RecordWidth)
            .Append("8220")
            .Append(entryAndAddendaCount.ToString("D6"))
            .Append(entryHash)
            .Append(0L.ToString("D12"))
            .Append(totalCreditMinorUnits.ToString("D12"))
            .Append(DefaultImmediateOrigin)
            .Append(new string(' ', 25))
            .Append(DefaultOdfi8)
            .Append("0000001")
            .ToString();
        lines.Add(EnsureWidth94(batchControl, "8"));

        // Calculate Block Count = ceil((lines.Count + 1) / 10)
        var linesIncludingFileControl = lines.Count + 1;
        var blockCount = (linesIncludingFileControl + BlockingFactor - 1) / BlockingFactor;

        // Record Type 9 — File Control
        var fileControl = new StringBuilder(RecordWidth)
            .Append("9")
            .Append(1.ToString("D6"))
            .Append(blockCount.ToString("D6"))
            .Append(entryAndAddendaCount.ToString("D8"))
            .Append(entryHash)
            .Append(0L.ToString("D12"))
            .Append(totalCreditMinorUnits.ToString("D12"))
            .Append(new string(' ', 39))
            .ToString();
        lines.Add(EnsureWidth94(fileControl, "9"));

        // Pad with 94 '9's to reach a strict multiple of 10 lines (Blocking Factor 10).
        var padCount = (BlockingFactor - (lines.Count % BlockingFactor)) % BlockingFactor;
        var padLine = new string('9', RecordWidth);
        for (var p = 0; p < padCount; p++)
        {
            lines.Add(padLine);
        }

        if (lines.Count % BlockingFactor != 0 || lines.Any(l => l.Length != RecordWidth))
        {
            throw new DomainException("NACHA_FORMAT_INVARIANT_FAILED", "Generated NACHA file violated 94-char or block-10 invariants.", 500);
        }

        var content = string.Join('\n', lines) + '\n';
        var bytes = Encoding.ASCII.GetBytes(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var cleanId = new string(batchId.Where(char.IsLetterOrDigit).ToArray());
        var fileName = $"NACHA_{secCode}_{DefaultOdfi8}_{generatedAtUtc:yyyyMMdd}_{generatedAtUtc:HHmmss}_{modifier}_{cleanId[^Math.Min(8, cleanId.Length)..]}.ach";

        return new GeneratedBatchFile(
            batchId,
            fileName,
            bytes,
            sha256,
            instructions.Count,
            Money.FromMinorUnits(totalCreditMinorUnits, currency),
            entryHash);
    }

    private static string PadRightTrunc(string? raw, int width)
    {
        var sanitized = new string((raw ?? string.Empty)
            .Select(c => c is >= ' ' and <= '~' ? char.ToUpperInvariant(c) : ' ')
            .ToArray());

        return sanitized.Length >= width
            ? sanitized[..width]
            : sanitized.PadRight(width, ' ');
    }

    private static string EnsureWidth94(string line, string recordType)
    {
        if (line.Length != RecordWidth)
        {
            throw new DomainException(
                "NACHA_RECORD_WIDTH_ERROR",
                $"NACHA record type '{recordType}' produced {line.Length} bytes instead of {RecordWidth}.",
                httpStatusCode: 500);
        }

        return line;
    }
}
