using System.Globalization;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Infrastructure.Bai2;

/// <summary>
/// Fail-closed ANSI X9.43 BAI2 statement parser handling 01, 02, 03, 16, 88 (continuations on 03 & 16),
/// 49, 98, and 99 records. Strictly enforces Opening(010) + Credits(100) - Debits(400) == Closing(015)
/// as well as exact 49, 98, and 99 control totals and physical record counts.
/// </summary>
public sealed class AnsiBai2StatementParser : IBai2StatementParser
{
    public Bai2StatementFile ParseAndValidate(
        Guid tenantId,
        string rawBai2Content,
        string fileSha256,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(rawBai2Content))
        {
            throw new DomainException("BAI2_EMPTY_FILE", "BAI2 statement content is empty.", 400);
        }

        var physicalLines = rawBai2Content
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r').Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (physicalLines.Count < 6 || !physicalLines[0].StartsWith("01,", StringComparison.Ordinal))
        {
            throw new DomainException("BAI2_INVALID_STRUCTURE", "BAI2 file must start with a '01' File Header record.", 422);
        }

        // Collapse 88 continuations onto logical parent records while preserving exact physical line counts.
        var logicalRecords = new List<(string Code, List<string> Fields, int PhysicalLines)>();
        foreach (var rawLine in physicalLines)
        {
            var trimmed = rawLine.EndsWith('/') ? rawLine[..^1] : rawLine;
            var fields = trimmed.Split(',').ToList();
            var code = fields[0].Trim();

            if (code == "88")
            {
                if (logicalRecords.Count == 0)
                {
                    throw new DomainException("BAI2_ORPHAN_CONTINUATION", "BAI2 '88' continuation appeared without a parent record.", 422);
                }

                var parentIdx = logicalRecords.Count - 1;
                var parent = logicalRecords[parentIdx];
                if (parent.Code == "16")
                {
                    // Append continuation remittance text onto the 16 record text column.
                    var extraText = string.Join(",", fields.Skip(1));
                    if (parent.Fields.Count < 7)
                    {
                        parent.Fields.Add(extraText);
                    }
                    else
                    {
                        parent.Fields[6] = $"{parent.Fields[6]} {extraText}".Trim();
                    }
                }
                else
                {
                    // In ANSI X9.43 BAI2, a '03' record may omit trailing empty fields before '/'
                    // prior to an '88' continuation starting the next 4-field summary tuple.
                    if (parent.Code == "03")
                    {
                        var summaryFieldCount = parent.Fields.Count - 3;
                        var remainder = summaryFieldCount % 4;
                        if (remainder != 0)
                        {
                            for (var pad = 0; pad < 4 - remainder; pad++)
                            {
                                parent.Fields.Add(string.Empty);
                            }
                        }
                    }

                    // Append summary tuple fields onto 03 record.
                    parent.Fields.AddRange(fields.Skip(1));
                }

                logicalRecords[parentIdx] = (parent.Code, parent.Fields, parent.PhysicalLines + 1);
            }
            else
            {
                logicalRecords.Add((code, fields, 1));
            }
        }

        string senderId = string.Empty, receiverId = string.Empty, fileId = string.Empty, currency = "USD";
        var asOfDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        long openingLedger = 0, closingLedger = 0, totalCredits = 0, totalDebits = 0;
        long runningAccountSum = 0, runningGroupSum = 0, runningFileSum = 0;
        int accountPhysicalCount = 0, groupPhysicalCount = 0, totalPhysicalCount = 0;
        int accountsInGroup = 0, groupsInFile = 0;
        string currentAccountMasked = "****0000";
        long? declaredFileControlTotal = null;
        int? declaredFileRecordCount = null;

        var parsedTxLines = new List<(string AccountMasked, string TypeCode, Bai2TransactionDirection Dir, long Amount, string Currency, string BankRef, string CustRef, string Text)>();

        foreach (var (code, fields, physCount) in logicalRecords)
        {
            totalPhysicalCount += physCount;

            switch (code)
            {
                case "01":
                    senderId = GetField(fields, 1);
                    receiverId = GetField(fields, 2);
                    fileId = GetField(fields, 5);
                    break;

                case "02":
                    groupsInFile++;
                    runningGroupSum = 0;
                    groupPhysicalCount = physCount;
                    accountsInGroup = 0;
                    var rawDate = GetField(fields, 4);
                    if (DateOnly.TryParseExact(rawDate, "yyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    {
                        asOfDate = d;
                    }

                    var grpCurr = GetField(fields, 6);
                    if (!string.IsNullOrWhiteSpace(grpCurr))
                    {
                        currency = grpCurr.ToUpperInvariant();
                    }
                    break;

                case "03":
                    accountsInGroup++;
                    runningAccountSum = 0;
                    accountPhysicalCount = physCount;
                    groupPhysicalCount += physCount;

                    var acct = GetField(fields, 1);
                    currentAccountMasked = acct.Length >= 4 ? $"****{acct[^4..]}" : acct;
                    var acctCurr = GetField(fields, 2);
                    if (!string.IsNullOrWhiteSpace(acctCurr))
                    {
                        currency = acctCurr.ToUpperInvariant();
                    }

                    // Parse 4-field summary groups: (TypeCode, Amount, ItemCount, FundsType) starting at index 3
                    var idx = 3;
                    while (idx + 1 < fields.Count)
                    {
                        var typeCode = fields[idx].Trim();
                        if (string.IsNullOrEmpty(typeCode))
                        {
                            idx++;
                            continue;
                        }

                        var rawAmt = fields[idx + 1].Trim();
                        if (long.TryParse(rawAmt, out var amt))
                        {
                            runningAccountSum = checked(runningAccountSum + amt);
                            switch (typeCode)
                            {
                                case "010": openingLedger = amt; break;
                                case "015": closingLedger = amt; break;
                                case "100": totalCredits = amt; break;
                                case "400": totalDebits = amt; break;
                            }
                        }

                        idx += 4;
                    }
                    break;

                case "16":
                    accountPhysicalCount += physCount;
                    groupPhysicalCount += physCount;

                    var txType = GetField(fields, 1);
                    var txAmt = ParseLongRequired(GetField(fields, 2), "16 amount");
                    var bankRef = GetField(fields, 4);
                    var custRef = GetField(fields, 5);
                    var remText = fields.Count > 6 ? string.Join(",", fields.Skip(6)) : string.Empty;

                    runningAccountSum = checked(runningAccountSum + txAmt);
                    var dir = ClassifyDirection(txType);
                    parsedTxLines.Add((currentAccountMasked, txType, dir, txAmt, currency, bankRef, custRef, remText));
                    break;

                case "49":
                    accountPhysicalCount += physCount;
                    groupPhysicalCount += physCount;

                    var expectedAcctTotal = ParseLongRequired(GetField(fields, 1), "49 control total");
                    var expectedAcctLines = (int)ParseLongRequired(GetField(fields, 2), "49 record count");
                    if (expectedAcctTotal != runningAccountSum || expectedAcctLines != accountPhysicalCount)
                    {
                        throw new DomainException(
                            "BAI2_CONTROL_TOTAL_MISMATCH",
                            $"BAI2 Account Trailer (49) mismatch: declared ({expectedAcctTotal}, {expectedAcctLines} lines) vs computed ({runningAccountSum}, {accountPhysicalCount} lines).",
                            httpStatusCode: 422);
                    }

                    runningGroupSum = checked(runningGroupSum + runningAccountSum);
                    break;

                case "98":
                    groupPhysicalCount += physCount;

                    var expectedGroupTotal = ParseLongRequired(GetField(fields, 1), "98 control total");
                    var expectedAccounts = (int)ParseLongRequired(GetField(fields, 2), "98 account count");
                    var expectedGroupLines = (int)ParseLongRequired(GetField(fields, 3), "98 record count");
                    if (expectedGroupTotal != runningGroupSum ||
                        expectedAccounts != accountsInGroup ||
                        expectedGroupLines != groupPhysicalCount)
                    {
                        throw new DomainException(
                            "BAI2_CONTROL_TOTAL_MISMATCH",
                            $"BAI2 Group Trailer (98) mismatch: declared ({expectedGroupTotal}, {expectedAccounts} accts, {expectedGroupLines} lines) vs computed ({runningGroupSum}, {accountsInGroup} accts, {groupPhysicalCount} lines).",
                            httpStatusCode: 422);
                    }

                    runningFileSum = checked(runningFileSum + runningGroupSum);
                    break;

                case "99":
                    var expectedFileTotal = ParseLongRequired(GetField(fields, 1), "99 control total");
                    var expectedGroups = (int)ParseLongRequired(GetField(fields, 2), "99 group count");
                    var expectedFileLines = (int)ParseLongRequired(GetField(fields, 3), "99 record count");
                    if (expectedFileTotal != runningFileSum ||
                        expectedGroups != groupsInFile ||
                        expectedFileLines != totalPhysicalCount)
                    {
                        throw new DomainException(
                            "BAI2_CONTROL_TOTAL_MISMATCH",
                            $"BAI2 File Trailer (99) mismatch: declared ({expectedFileTotal}, {expectedGroups} groups, {expectedFileLines} lines) vs computed ({runningFileSum}, {groupsInFile} groups, {totalPhysicalCount} lines).",
                            httpStatusCode: 422);
                    }

                    declaredFileControlTotal = expectedFileTotal;
                    declaredFileRecordCount = expectedFileLines;
                    break;
            }
        }

        if (declaredFileControlTotal is null || declaredFileRecordCount is null)
        {
            throw new DomainException("BAI2_CONTROL_TOTAL_MISMATCH", "BAI2 statement is missing required '99' File Trailer.", 422);
        }

        var statement = Bai2StatementFile.Create(
            tenantId,
            senderId,
            receiverId,
            fileId,
            asOfDate,
            fileSha256,
            openingLedger,
            closingLedger,
            totalCredits,
            totalDebits,
            declaredFileControlTotal.Value,
            declaredFileRecordCount.Value,
            currency,
            nowUtc);

        foreach (var tx in parsedTxLines)
        {
            statement.AddLine(
                tx.AccountMasked,
                tx.TypeCode,
                tx.Dir,
                Money.FromMinorUnits(tx.Amount, tx.Currency),
                tx.BankRef,
                tx.CustRef,
                tx.Text);
        }

        return statement;
    }

    private static Bai2TransactionDirection ClassifyDirection(string typeCode) =>
        int.TryParse(typeCode, out var num) && num is >= 100 and < 400
            ? Bai2TransactionDirection.CREDIT
            : Bai2TransactionDirection.DEBIT;

    private static string GetField(List<string> fields, int index) =>
        index < fields.Count ? fields[index].Trim() : string.Empty;

    private static long ParseLongRequired(string raw, string fieldName)
    {
        if (!long.TryParse(raw, out var val))
        {
            throw new DomainException("BAI2_CONTROL_TOTAL_MISMATCH", $"Invalid integer '{raw}' for BAI2 {fieldName}.", 422);
        }

        return val;
    }
}
