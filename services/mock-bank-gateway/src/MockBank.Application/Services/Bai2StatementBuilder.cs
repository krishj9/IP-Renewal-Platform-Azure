using System.Security.Cryptography;
using System.Text;

namespace MockBank.Application.Services;

public sealed record Bai2LineInput(
    string TypeCode,         // 165 (Credit ACH/Card) | 455 (Debit ACH) | 495 (Wire/Card Disbursement) | 699 (Bank Fee)
    bool IsCredit,
    long AmountMinorUnits,
    string BankReference,
    string CustomerReference,
    string RemittanceText,
    string? ContinuationText = null);

public sealed record BuiltBai2Statement(
    string FileId,
    string FileName,
    DateOnly AsOfDate,
    long OpeningLedgerMinorUnits,
    long ClosingLedgerMinorUnits,
    long TotalCreditsMinorUnits,
    long TotalDebitsMinorUnits,
    long FileControlTotalMinorUnits,
    int TransactionCount,
    int PhysicalRecordCount,
    string Currency,
    string FileSha256,
    string RawBai2Content);

/// <summary>
/// Deterministic ANSI X9.43 BAI2 generator producing strictly balanced 01/02/03/88/16/49/98/99 records
/// verified against the IP Platform's AnsiBai2StatementParser control-total and line-count invariants.
/// </summary>
public sealed class Bai2StatementBuilder
{
    public const string DefaultSenderRouting = "021000021";
    public const string DefaultReceiverId = "IPPLATFORMSVC";
    public const string DefaultAccountNumber = "440099887766";

    public BuiltBai2Statement Build(
        DateOnly asOfDate,
        long openingLedgerMinorUnits,
        string currency,
        IReadOnlyList<Bai2LineInput> transactions,
        DateTimeOffset nowUtc)
    {
        var cleanCurrency = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();
        var fileId = $"BAI2{nowUtc:yyMMddHHmmss}";
        var fileName = $"{fileId}.bai2";

        long totalCredits = 0;
        long totalDebits = 0;
        int creditCount = 0;
        int debitCount = 0;

        foreach (var tx in transactions)
        {
            if (tx.IsCredit)
            {
                totalCredits = checked(totalCredits + tx.AmountMinorUnits);
                creditCount++;
            }
            else
            {
                totalDebits = checked(totalDebits + tx.AmountMinorUnits);
                debitCount++;
            }
        }

        var closingLedger = checked(openingLedgerMinorUnits + totalCredits - totalDebits);

        // Sum of amounts across 03 + 88 summary tuples: 010 + 015 + 100 + 400
        var summarySum = checked(openingLedgerMinorUnits + closingLedger + totalCredits + totalDebits);
        // Sum of all 16 detail amounts
        var detailSum = checked(totalCredits + totalDebits);
        var accountControlTotal = checked(summarySum + detailSum);

        var lines = new List<string>
        {
            $"01,{DefaultSenderRouting},{DefaultReceiverId},{nowUtc:yyMMdd},{nowUtc:HHmm},{fileId},80,1,2/",
            $"02,{DefaultReceiverId},{DefaultSenderRouting},1,{asOfDate:yyMMdd},2359,{cleanCurrency},2/",
            $"03,{DefaultAccountNumber},{cleanCurrency},010,{openingLedgerMinorUnits},,,015,{closingLedger},/",
            $"88,100,{totalCredits},{creditCount},,400,{totalDebits},{debitCount},/"
        };

        var accountPhysicalLines = 2; // 03 + 88

        foreach (var tx in transactions)
        {
            var safeRemit = SanitizeBai2Field(tx.RemittanceText);
            var safeBankRef = SanitizeBai2Field(tx.BankReference);
            var safeCustRef = SanitizeBai2Field(tx.CustomerReference);
            lines.Add($"16,{tx.TypeCode},{tx.AmountMinorUnits},0,{safeBankRef},{safeCustRef},{safeRemit}/");
            accountPhysicalLines++;

            if (!string.IsNullOrWhiteSpace(tx.ContinuationText))
            {
                lines.Add($"88,{SanitizeBai2Field(tx.ContinuationText)}/");
                accountPhysicalLines++;
            }
        }

        // 49 Account Trailer (includes 03, its 88, all 16 + 88 lines, and 49 itself)
        accountPhysicalLines++;
        lines.Add($"49,{accountControlTotal},{accountPhysicalLines}/");

        // 98 Group Trailer (02 + account lines + 98 itself)
        var groupPhysicalLines = accountPhysicalLines + 2;
        lines.Add($"98,{accountControlTotal},1,{groupPhysicalLines}/");

        // 99 File Trailer (01 + group lines + 99 itself)
        var filePhysicalLines = groupPhysicalLines + 2;
        lines.Add($"99,{accountControlTotal},1,{filePhysicalLines}/");

        var rawContent = string.Join('\n', lines) + "\n";
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(rawContent)));

        return new BuiltBai2Statement(
            fileId,
            fileName,
            asOfDate,
            openingLedgerMinorUnits,
            closingLedger,
            totalCredits,
            totalDebits,
            accountControlTotal,
            transactions.Count,
            filePhysicalLines,
            cleanCurrency,
            sha256,
            rawContent);
    }

    private static string SanitizeBai2Field(string value) =>
        (value ?? string.Empty).Replace('/', '-').Replace(',', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
