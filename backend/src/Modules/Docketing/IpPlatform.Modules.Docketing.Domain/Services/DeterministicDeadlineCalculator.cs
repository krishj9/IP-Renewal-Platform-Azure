using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;

namespace IpPlatform.Modules.Docketing.Domain.Services;

public static class DeterministicDeadlineCalculator
{
    public static readonly RuleVersion UsPatentRuleVersion = RuleVersion.Create("US-PAT-MAINT-V1");
    public static readonly RuleVersion EpPatentRuleVersion = RuleVersion.Create("EP-PAT-ANNUAL-V1");
    public static readonly RuleVersion TrademarkRuleVersion = RuleVersion.Create("TM-RENEWAL-V1");
    public static readonly RuleVersion GenericPatentRuleVersion = RuleVersion.Create("GENERIC-PAT-ANNUAL-V1");

    public static IReadOnlyList<DocketEvent> CalculateInitialEvents(
        IpAsset asset,
        DateOnly asOfDate,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(asset);

        if (asset.AssetType == AssetType.TRADEMARK)
        {
            return [CalculateTrademarkRenewal(asset, createdAtUtc)];
        }

        return asset.Jurisdiction.Value switch
        {
            "US" => CalculateUsPatentMaintenance(asset, createdAtUtc),
            "EP" => [CalculateEpPatentAnnualRenewal(asset, asOfDate, createdAtUtc)],
            _ => [CalculateGenericPatentAnnualRenewal(asset, asOfDate, createdAtUtc)]
        };
    }

    public static DocketEvent? CalculateNextWindow(
        IpAsset asset,
        string completedWindowLabel,
        DateOnly completedDueDate,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var normalized = completedWindowLabel.Trim().ToUpperInvariant();

        if (asset.AssetType == AssetType.TRADEMARK)
        {
            var nextCycle = ParseTrailingNumber(normalized, "TM-", "YR", defaultValue: 10) + 10;
            var rawDue = completedDueDate.AddYears(10);
            var openDate = rawDue.AddMonths(-6);
            var dueDate = RollOverWeekend(rawDue);
            var graceEnd = RollOverWeekend(rawDue.AddMonths(6));
            return DocketEvent.CreateUnverified(
                asset.TenantId,
                asset.Id,
                DocketEventType.TRADEMARK_RENEWAL,
                $"TM-{nextCycle}YR",
                DeadlineWindow.Create(openDate, rawDue, dueDate, graceEnd),
                TrademarkRuleVersion,
                createdAtUtc);
        }

        if (string.Equals(asset.Jurisdiction.Value, "EP", StringComparison.Ordinal))
        {
            var currentYear = ParseTrailingNumber(normalized, "EP-YR-", string.Empty, defaultValue: 3);
            var nextYear = currentYear + 1;
            if (nextYear > 20)
            {
                return null;
            }

            var anchor = asset.FilingDate ?? asset.GrantDate;
            var rawDue = EndOfMonth(anchor.AddYears(nextYear));
            var openDate = rawDue.AddMonths(-12);
            var dueDate = RollOverWeekend(rawDue);
            var graceEnd = RollOverWeekend(rawDue.AddMonths(6));
            return DocketEvent.CreateUnverified(
                asset.TenantId,
                asset.Id,
                DocketEventType.ANNUAL_RENEWAL,
                $"EP-YR-{nextYear:00}",
                DeadlineWindow.Create(openDate, rawDue, dueDate, graceEnd),
                EpPatentRuleVersion,
                createdAtUtc);
        }

        if (string.Equals(asset.Jurisdiction.Value, "US", StringComparison.Ordinal))
        {
            // US patents pre-generate 3.5, 7.5, and 11.5yr windows at asset creation.
            return null;
        }

        var genericYear = ParseTrailingNumber(normalized, $"{asset.Jurisdiction.Value}-ANN-", string.Empty, defaultValue: 1);
        var nextGenericYear = genericYear + 1;
        if (nextGenericYear > 20)
        {
            return null;
        }

        var nextRawDue = asset.GrantDate.AddYears(nextGenericYear);
        var nextOpen = nextRawDue.AddMonths(-6);
        var nextDue = RollOverWeekend(nextRawDue);
        var nextGrace = RollOverWeekend(nextRawDue.AddMonths(6));
        return DocketEvent.CreateUnverified(
            asset.TenantId,
            asset.Id,
            DocketEventType.ANNUAL_RENEWAL,
            $"{asset.Jurisdiction.Value}-ANN-{nextGenericYear:00}",
            DeadlineWindow.Create(nextOpen, nextRawDue, nextDue, nextGrace),
            GenericPatentRuleVersion,
            createdAtUtc);
    }

    private static int ParseTrailingNumber(string label, string prefix, string suffix, int defaultValue)
    {
        var work = label;
        if (prefix.Length > 0 && work.StartsWith(prefix, StringComparison.Ordinal))
        {
            work = work[prefix.Length..];
        }

        if (suffix.Length > 0 && work.EndsWith(suffix, StringComparison.Ordinal))
        {
            work = work[..^suffix.Length];
        }

        return int.TryParse(work, out var parsed) ? parsed : defaultValue;
    }

    private static IReadOnlyList<DocketEvent> CalculateUsPatentMaintenance(
        IpAsset asset,
        DateTimeOffset createdAtUtc)
    {
        var specs = new (string Label, int OpenMonths, int DueMonths)[]
        {
            ("US-3.5YR", 36, 42),
            ("US-7.5YR", 84, 90),
            ("US-11.5YR", 132, 138)
        };

        var events = new List<DocketEvent>(specs.Length);
        foreach (var (label, openMonths, dueMonths) in specs)
        {
            var openDate = asset.GrantDate.AddMonths(openMonths);
            var rawDueDate = asset.GrantDate.AddMonths(dueMonths);
            var dueDate = RollOverWeekend(rawDueDate);
            var graceEndDate = RollOverWeekend(rawDueDate.AddMonths(6));

            var window = DeadlineWindow.Create(openDate, rawDueDate, dueDate, graceEndDate);
            events.Add(DocketEvent.CreateUnverified(
                asset.TenantId,
                asset.Id,
                DocketEventType.MAINTENANCE_FEE,
                label,
                window,
                UsPatentRuleVersion,
                createdAtUtc));
        }

        return events;
    }

    private static DocketEvent CalculateEpPatentAnnualRenewal(
        IpAsset asset,
        DateOnly asOfDate,
        DateTimeOffset createdAtUtc)
    {
        // Anchor on filing_date when supplied, otherwise fall back to grant_date.
        // EP renewal fees fall due on the last day of the anniversary month (years 3..20).
        var anchorDate = asset.FilingDate ?? asset.GrantDate;
        var selectedYear = 3;
        DateOnly rawDueDate = EndOfMonth(anchorDate.AddYears(selectedYear));

        while (selectedYear < 20 && rawDueDate <= asOfDate)
        {
            selectedYear++;
            rawDueDate = EndOfMonth(anchorDate.AddYears(selectedYear));
        }

        var openDate = rawDueDate.AddMonths(-12);
        var dueDate = RollOverWeekend(rawDueDate);
        var graceEndDate = RollOverWeekend(rawDueDate.AddMonths(6));

        var window = DeadlineWindow.Create(openDate, rawDueDate, dueDate, graceEndDate);
        return DocketEvent.CreateUnverified(
            asset.TenantId,
            asset.Id,
            DocketEventType.ANNUAL_RENEWAL,
            $"EP-YR-{selectedYear:00}",
            window,
            EpPatentRuleVersion,
            createdAtUtc);
    }

    private static DocketEvent CalculateTrademarkRenewal(
        IpAsset asset,
        DateTimeOffset createdAtUtc)
    {
        var rawDueDate = asset.GrantDate.AddYears(10);
        var openDate = rawDueDate.AddMonths(-6);
        var dueDate = RollOverWeekend(rawDueDate);
        var graceEndDate = RollOverWeekend(rawDueDate.AddMonths(6));

        var window = DeadlineWindow.Create(openDate, rawDueDate, dueDate, graceEndDate);
        return DocketEvent.CreateUnverified(
            asset.TenantId,
            asset.Id,
            DocketEventType.TRADEMARK_RENEWAL,
            "TM-10YR",
            window,
            TrademarkRuleVersion,
            createdAtUtc);
    }

    private static DocketEvent CalculateGenericPatentAnnualRenewal(
        IpAsset asset,
        DateOnly asOfDate,
        DateTimeOffset createdAtUtc)
    {
        var year = 1;
        var rawDueDate = asset.GrantDate.AddYears(year);
        while (year < 20 && rawDueDate <= asOfDate)
        {
            year++;
            rawDueDate = asset.GrantDate.AddYears(year);
        }

        var openDate = rawDueDate.AddMonths(-6);
        var dueDate = RollOverWeekend(rawDueDate);
        var graceEndDate = RollOverWeekend(rawDueDate.AddMonths(6));

        var window = DeadlineWindow.Create(openDate, rawDueDate, dueDate, graceEndDate);
        return DocketEvent.CreateUnverified(
            asset.TenantId,
            asset.Id,
            DocketEventType.ANNUAL_RENEWAL,
            $"{asset.Jurisdiction.Value}-ANN-{year:00}",
            window,
            GenericPatentRuleVersion,
            createdAtUtc);
    }

    public static DateOnly RollOverWeekend(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => date.AddDays(2),
        DayOfWeek.Sunday => date.AddDays(1),
        _ => date
    };

    private static DateOnly EndOfMonth(DateOnly date) =>
        new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
}
