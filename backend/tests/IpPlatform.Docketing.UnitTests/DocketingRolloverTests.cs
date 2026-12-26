using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Services;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Docketing.UnitTests;

public sealed class DocketingRolloverTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset NowUtc = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EpPatent_RollOver_SchedulesNextAnnualUnverifiedWindow()
    {
        var asset = IpAsset.Create(
            TenantId,
            AssetType.PATENT,
            JurisdictionCode.Create("EP"),
            "Precision Valve",
            "EP4001234",
            new DateOnly(2025, 2, 1),
            new DateOnly(2022, 5, 10),
            NowUtc);

        var next = DeterministicDeadlineCalculator.CalculateNextWindow(
            asset,
            "EP-YR-04",
            new DateOnly(2026, 6, 1),
            NowUtc);

        Assert.NotNull(next);
        Assert.Equal("EP-YR-05", next!.WindowLabel);
        Assert.Equal(VerificationStatus.UNVERIFIED, next.VerificationStatus);
        Assert.Equal(new DateOnly(2027, 5, 31), next.Window.DueDate);
    }

    [Fact]
    public void Trademark_RollOver_SchedulesNextTenYearWindow()
    {
        var asset = IpAsset.Create(
            TenantId,
            AssetType.TRADEMARK,
            JurisdictionCode.Create("US"),
            "ACME ROBOTICS",
            "TM9988776",
            new DateOnly(2021, 6, 15),
            null,
            NowUtc);

        var next = DeterministicDeadlineCalculator.CalculateNextWindow(
            asset,
            "TM-10YR",
            new DateOnly(2031, 6, 16),
            NowUtc);

        Assert.NotNull(next);
        Assert.Equal("TM-20YR", next!.WindowLabel);
        Assert.Equal(VerificationStatus.UNVERIFIED, next.VerificationStatus);
        Assert.Equal(new DateOnly(2041, 6, 17), next.Window.DueDate); // 2041-06-16 is Sunday -> Mon 17th
    }
}
