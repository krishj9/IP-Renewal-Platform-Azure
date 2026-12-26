using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Services;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Docketing.UnitTests;

public sealed class DeterministicDeadlineCalculatorTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset NowUtc = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UsPatent_GeneratesThreeMaintenanceWindows_WithExpectedDates()
    {
        // Grant date: 2026-01-15 -> 3.5y: 2029-07-15 (Sunday -> 2029-07-16 Mon)
        //                           7.5y: 2033-07-15 (Friday -> 2033-07-15)
        //                          11.5y: 2037-07-15 (Wednesday -> 2037-07-15)
        var grantDate = new DateOnly(2026, 1, 15);
        var asset = IpAsset.Create(
            TenantId,
            AssetType.PATENT,
            JurisdictionCode.Create("US"),
            "Autonomous Navigation System",
            "US12345678B2",
            grantDate,
            new DateOnly(2024, 3, 10),
            NowUtc);

        var events = DeterministicDeadlineCalculator.CalculateInitialEvents(
            asset,
            new DateOnly(2026, 1, 15),
            NowUtc);

        Assert.Equal(3, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(VerificationStatus.UNVERIFIED, e.VerificationStatus);
            Assert.Equal(DocketEventType.MAINTENANCE_FEE, e.EventType);
            Assert.Equal("US-PAT-MAINT-V1", e.RuleVersion.Value);
        });

        var w1 = events.Single(e => e.WindowLabel == "US-3.5YR");
        Assert.Equal(new DateOnly(2029, 7, 15), w1.Window.RawDueDate);
        Assert.Equal(DayOfWeek.Sunday, w1.Window.RawDueDate.DayOfWeek);
        Assert.Equal(new DateOnly(2029, 7, 16), w1.Window.DueDate);
        Assert.Equal(new DateOnly(2029, 1, 15), w1.Window.WindowOpenDate);
        Assert.Equal(new DateOnly(2030, 1, 15), w1.Window.GraceEndDate);

        var w2 = events.Single(e => e.WindowLabel == "US-7.5YR");
        Assert.Equal(new DateOnly(2033, 7, 15), w2.Window.DueDate);

        var w3 = events.Single(e => e.WindowLabel == "US-11.5YR");
        Assert.Equal(new DateOnly(2037, 7, 15), w3.Window.DueDate);
    }

    [Fact]
    public void RollOverWeekend_ShiftsSaturdayAndSundayToMonday()
    {
        var saturday = new DateOnly(2026, 12, 26);
        var sunday = new DateOnly(2026, 12, 27);
        var monday = new DateOnly(2026, 12, 28);

        Assert.Equal(monday, DeterministicDeadlineCalculator.RollOverWeekend(saturday));
        Assert.Equal(monday, DeterministicDeadlineCalculator.RollOverWeekend(sunday));
        Assert.Equal(monday, DeterministicDeadlineCalculator.RollOverWeekend(monday));
    }

    [Fact]
    public void EpPatent_UsesFilingDate_AndRollsToNextAnnualWindow()
    {
        // Filed 2022-05-10 -> Yr 3 due 2025-05-31 (past), Yr 4 due 2026-05-31 (Sunday -> 2026-06-01)
        var asset = IpAsset.Create(
            TenantId,
            AssetType.PATENT,
            JurisdictionCode.Create("EP"),
            "Precision Actuator Assembly",
            "EP4001234",
            new DateOnly(2025, 2, 1),
            new DateOnly(2022, 5, 10),
            NowUtc);

        var events = DeterministicDeadlineCalculator.CalculateInitialEvents(
            asset,
            new DateOnly(2026, 1, 15),
            NowUtc);

        var ev = Assert.Single(events);
        Assert.Equal("EP-YR-04", ev.WindowLabel);
        Assert.Equal("EP-PAT-ANNUAL-V1", ev.RuleVersion.Value);
        Assert.Equal(DocketEventType.ANNUAL_RENEWAL, ev.EventType);
        Assert.Equal(new DateOnly(2026, 5, 31), ev.Window.RawDueDate);
        Assert.Equal(new DateOnly(2026, 6, 1), ev.Window.DueDate);
        Assert.Equal(VerificationStatus.UNVERIFIED, ev.VerificationStatus);
    }

    [Fact]
    public void EpPatent_FallsBackToGrantDate_WhenFilingDateIsNull()
    {
        var asset = IpAsset.Create(
            TenantId,
            AssetType.PATENT,
            JurisdictionCode.Create("EP"),
            "Optics Calibration Method",
            "EP5009999",
            new DateOnly(2025, 3, 12),
            null,
            NowUtc);

        var events = DeterministicDeadlineCalculator.CalculateInitialEvents(
            asset,
            new DateOnly(2026, 1, 15),
            NowUtc);

        var ev = Assert.Single(events);
        Assert.Equal("EP-YR-03", ev.WindowLabel);
        Assert.Equal(new DateOnly(2028, 3, 31), ev.Window.RawDueDate);
        Assert.Equal(new DateOnly(2028, 3, 31), ev.Window.DueDate);
    }

    [Fact]
    public void Trademark_GeneratesTenYearRenewalWindow_WithWeekendRollover()
    {
        // 2019-06-15 + 10y = 2029-06-15 (Friday); 2020-06-14 + 10y = 2030-06-14 (Friday)
        // 2021-06-15 + 10y = 2031-06-15 (Sunday -> 2031-06-16 Monday)
        var asset = IpAsset.Create(
            TenantId,
            AssetType.TRADEMARK,
            JurisdictionCode.Create("US"),
            "ACME ROBOTICS",
            "TM9988776",
            new DateOnly(2021, 6, 15),
            null,
            NowUtc);

        var events = DeterministicDeadlineCalculator.CalculateInitialEvents(
            asset,
            new DateOnly(2026, 1, 15),
            NowUtc);

        var ev = Assert.Single(events);
        Assert.Equal("TM-10YR", ev.WindowLabel);
        Assert.Equal("TM-RENEWAL-V1", ev.RuleVersion.Value);
        Assert.Equal(DocketEventType.TRADEMARK_RENEWAL, ev.EventType);
        Assert.Equal(new DateOnly(2031, 6, 15), ev.Window.RawDueDate);
        Assert.Equal(new DateOnly(2031, 6, 16), ev.Window.DueDate);
        Assert.Equal(new DateOnly(2030, 12, 15), ev.Window.WindowOpenDate);
        Assert.Equal(new DateOnly(2031, 12, 15), ev.Window.GraceEndDate);
    }
}
