using System.Security.Cryptography;
using System.Text;

namespace MockBank.Application.Services;

public sealed record ParsedNachaEntry(
    string TraceNumber,
    string ReceivingDfiRouting9Digits,
    long AmountMinorUnits,
    string IdentificationNumber,
    string PayeeName,
    string AddendaText);

public sealed record NachaValidationResult(
    bool IsValid,
    string BatchId,
    string? ErrorDetail,
    string ComputedEntryHash,
    long TotalCreditMinorUnits,
    long TotalDebitMinorUnits,
    IReadOnlyList<ParsedNachaEntry> Entries);

public sealed record ParsedVirtualCardEntry(
    int SequenceNumber,
    string IdempotencyKey,
    string PayeeVendorId,
    long ExactCapMinorUnits,
    string Currency,
    string OfficialNumber);

public sealed record VirtualCardValidationResult(
    bool IsValid,
    string BatchId,
    string Currency,
    long ControlTotalMinorUnits,
    string? ErrorDetail,
    IReadOnlyList<ParsedVirtualCardEntry> Entries);

/// <summary>
/// Strict fixed-width 94-character ANSI NACHA validator (records 1, 5, 6, 7, 8, 9, entry hash mod 10^10,
/// and blocking factor 10) plus Commercial Virtual Card H/D/T + SHA-256 detail validator.
/// </summary>
public sealed class BankBatchFileValidator
{
    public const int NachaRecordWidth = 94;
    public const int NachaBlockingFactor = 10;

    public NachaValidationResult ValidateNacha(string plaintext, string fallbackBatchId)
    {
        var rawLines = plaintext
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        if (rawLines.Length < 4)
        {
            return new NachaValidationResult(false, fallbackBatchId, "NACHA file has fewer than 4 records.", "0000000000", 0, 0, []);
        }

        if (rawLines.Length % NachaBlockingFactor != 0)
        {
            return new NachaValidationResult(
                false,
                fallbackBatchId,
                $"NACHA record count ({rawLines.Length}) is not a multiple of Blocking Factor {NachaBlockingFactor}.",
                "0000000000",
                0,
                0,
                []);
        }

        for (var i = 0; i < rawLines.Length; i++)
        {
            if (rawLines[i].Length != NachaRecordWidth)
            {
                return new NachaValidationResult(
                    false,
                    fallbackBatchId,
                    $"Line {i + 1} has length {rawLines[i].Length}; expected exact {NachaRecordWidth} characters.",
                    "0000000000",
                    0,
                    0,
                    []);
            }
        }

        if (!rawLines[0].StartsWith("101", StringComparison.Ordinal))
        {
            return new NachaValidationResult(false, fallbackBatchId, "Missing valid Type 1 File Header (must start with '101').", "0000000000", 0, 0, []);
        }

        // Batch reference sits in File Header cols 87-94 (0-indexed 86..94) or fallback from filename.
        var headerRef = rawLines[0][86..94].Trim();
        var batchId = string.IsNullOrWhiteSpace(fallbackBatchId) ? headerRef : fallbackBatchId;

        var entries = new List<ParsedNachaEntry>();
        long entryHashSum = 0;
        long totalCredits = 0;
        long totalDebits = 0;
        int entryAndAddendaCount = 0;
        bool sawBatchControl = false;
        bool sawFileControl = false;

        foreach (var line in rawLines)
        {
            if (line == new string('9', NachaRecordWidth))
            {
                continue; // 9-padding line for blocking factor 10
            }

            switch (line[0])
            {
                case '1':
                case '5':
                    break;

                case '6':
                {
                    entryAndAddendaCount++;
                    var txCode = line[1..3];
                    var rdfi8 = line[3..11];
                    var checkDigit = line[11];
                    var amountStr = line[29..39];
                    var idNum = line[39..54].Trim();
                    var payee = line[54..76].Trim();
                    var trace = line[79..94].Trim();

                    if (!long.TryParse(rdfi8, out var rdfiVal) || !long.TryParse(amountStr, out var amount))
                    {
                        return new NachaValidationResult(false, batchId, $"Malformed Type 6 entry detail on trace '{trace}'.", "0000000000", 0, 0, []);
                    }

                    entryHashSum = checked(entryHashSum + rdfiVal);
                    if (txCode is "27" or "37")
                    {
                        totalDebits = checked(totalDebits + amount);
                    }
                    else
                    {
                        totalCredits = checked(totalCredits + amount);
                    }

                    entries.Add(new ParsedNachaEntry(trace, $"{rdfi8}{checkDigit}", amount, idNum, payee, string.Empty));
                    break;
                }

                case '7':
                {
                    entryAndAddendaCount++;
                    if (entries.Count > 0 && line.StartsWith("705", StringComparison.Ordinal))
                    {
                        var addendaText = line[3..83].Trim();
                        var last = entries[^1];
                        var combined = string.IsNullOrEmpty(last.AddendaText)
                            ? addendaText
                            : $"{last.AddendaText} {addendaText}";
                        entries[^1] = last with { AddendaText = combined };
                    }
                    break;
                }

                case '8':
                {
                    sawBatchControl = true;
                    var expectedHash = (entryHashSum % 10_000_000_000L).ToString("D10");
                    var declaredCount = int.Parse(line[4..10]);
                    var declaredHash = line[10..20];
                    var declaredDebit = long.Parse(line[20..32]);
                    var declaredCredit = long.Parse(line[32..44]);

                    if (declaredCount != entryAndAddendaCount ||
                        declaredHash != expectedHash ||
                        declaredDebit != totalDebits ||
                        declaredCredit != totalCredits)
                    {
                        return new NachaValidationResult(
                            false,
                            batchId,
                            $"Type 8 Batch Control mismatch: declared (count={declaredCount}, hash={declaredHash}, credit={declaredCredit}) vs computed (count={entryAndAddendaCount}, hash={expectedHash}, credit={totalCredits}).",
                            expectedHash,
                            totalCredits,
                            totalDebits,
                            entries);
                    }
                    break;
                }

                case '9':
                {
                    sawFileControl = true;
                    var expectedHash = (entryHashSum % 10_000_000_000L).ToString("D10");
                    var declaredBlocks = int.Parse(line[7..13]);
                    var expectedBlocks = rawLines.Length / NachaBlockingFactor;
                    var declaredCount = int.Parse(line[13..21]);
                    var declaredHash = line[21..31];
                    var declaredDebit = long.Parse(line[31..43]);
                    var declaredCredit = long.Parse(line[43..55]);

                    if (declaredBlocks != expectedBlocks ||
                        declaredCount != entryAndAddendaCount ||
                        declaredHash != expectedHash ||
                        declaredDebit != totalDebits ||
                        declaredCredit != totalCredits)
                    {
                        return new NachaValidationResult(
                            false,
                            batchId,
                            $"Type 9 File Control mismatch: declared (blocks={declaredBlocks}, count={declaredCount}, hash={declaredHash}, credit={declaredCredit}) vs computed (blocks={expectedBlocks}, count={entryAndAddendaCount}, hash={expectedHash}, credit={totalCredits}).",
                            expectedHash,
                            totalCredits,
                            totalDebits,
                            entries);
                    }
                    break;
                }

                default:
                    return new NachaValidationResult(false, batchId, $"Unexpected NACHA record type '{line[0]}'.", "0000000000", 0, 0, []);
            }
        }

        var finalHash = (entryHashSum % 10_000_000_000L).ToString("D10");
        if (!sawBatchControl || !sawFileControl || entries.Count == 0)
        {
            return new NachaValidationResult(false, batchId, "NACHA file missing Type 6 entries, Type 8 Batch Control, or Type 9 File Control.", finalHash, totalCredits, totalDebits, entries);
        }

        return new NachaValidationResult(true, batchId, null, finalHash, totalCredits, totalDebits, entries);
    }

    public VirtualCardValidationResult ValidateVirtualCardBatch(string plaintext, string fallbackBatchId)
    {
        var lines = plaintext
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        if (lines.Length < 3 || !lines[0].StartsWith("H|", StringComparison.Ordinal))
        {
            return new VirtualCardValidationResult(false, fallbackBatchId, "USD", 0, "Virtual Card batch must begin with 'H|' header and include detail and trailer lines.", []);
        }

        var headerParts = lines[0].Split('|');
        var batchId = headerParts.Length > 1 && !string.IsNullOrWhiteSpace(headerParts[1]) ? headerParts[1].Trim() : fallbackBatchId;
        var currency = headerParts.Length > 5 ? headerParts[5].Trim().ToUpperInvariant() : "USD";

        var detailSb = new StringBuilder();
        var entries = new List<ParsedVirtualCardEntry>();
        long computedTotal = 0;
        string? trailerLine = null;

        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("D|", StringComparison.Ordinal))
            {
                detailSb.Append(line).Append('\n');
                var parts = line.Split('|');
                if (parts.Length < 12 || !int.TryParse(parts[1], out var seq) || !long.TryParse(parts[6], out var cap))
                {
                    return new VirtualCardValidationResult(false, batchId, currency, computedTotal, $"Malformed Virtual Card detail line: {line}", entries);
                }

                computedTotal = checked(computedTotal + cap);
                entries.Add(new ParsedVirtualCardEntry(seq, parts[2].Trim(), parts[4].Trim(), cap, parts[7].Trim().ToUpperInvariant(), parts[11].Trim()));
            }
            else if (line.StartsWith("T|", StringComparison.Ordinal))
            {
                trailerLine = line;
            }
        }

        if (trailerLine is null)
        {
            return new VirtualCardValidationResult(false, batchId, currency, computedTotal, "Missing 'T|' trailer record.", entries);
        }

        var trailerParts = trailerLine.Split('|');
        if (trailerParts.Length < 5 ||
            !int.TryParse(trailerParts[2], out var declaredCount) ||
            !long.TryParse(trailerParts[3], out var declaredTotal))
        {
            return new VirtualCardValidationResult(false, batchId, currency, computedTotal, "Malformed 'T|' trailer record.", entries);
        }

        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(detailSb.ToString())));
        if (declaredCount != entries.Count ||
            declaredTotal != computedTotal ||
            !string.Equals(trailerParts[4].Trim(), expectedSha, StringComparison.OrdinalIgnoreCase))
        {
            return new VirtualCardValidationResult(
                false,
                batchId,
                currency,
                computedTotal,
                $"Virtual Card trailer mismatch: declared (count={declaredCount}, total={declaredTotal}) vs computed (count={entries.Count}, total={computedTotal}).",
                entries);
        }

        return new VirtualCardValidationResult(true, batchId, currency, computedTotal, null, entries);
    }

    public static string ExtractIdempotencyKeyFromAddenda(string addendaText, string fallback)
    {
        if (string.IsNullOrWhiteSpace(addendaText))
        {
            return fallback;
        }

        // Matches NachaFileGenerator addenda format: "REF*IK*<idempotencyKey>*ORD*..."
        var marker = "REF*IK*";
        var idx = addendaText.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var rest = addendaText[(idx + marker.Length)..];
            var end = rest.IndexOf('*', StringComparison.Ordinal);
            var candidate = (end >= 0 ? rest[..end] : rest).Trim().TrimEnd('\\');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return fallback;
    }
}
