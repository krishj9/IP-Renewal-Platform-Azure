using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Services;

public static class FeeScheduleCalculator
{
    public const long DefaultPlatformServiceFeeMinorUnits = 15_000L; // $150.00
    public const long DefaultLocalAgentFeeMinorUnits = 15_000L;      // $150.00
    public const long FeeVarianceToleranceMinorUnits = 2_500L;       // $25.00

    public static PtoChannel ResolveChannel(string jurisdictionCode)
    {
        var normalized = jurisdictionCode.Trim().ToUpperInvariant();
        return normalized switch
        {
            "US" => PtoChannel.BULK_CSV,
            "EP" or "GB" or "DE" => PtoChannel.API_REST,
            _ => PtoChannel.LOCAL_AGENT
        };
    }

    public static FeeBreakdown CalculateQuote(
        string assetType,
        string jurisdictionCode,
        string windowLabel)
    {
        var normalizedType = assetType.Trim().ToUpperInvariant();
        var normalizedJur = jurisdictionCode.Trim().ToUpperInvariant();
        var normalizedWindow = windowLabel.Trim().ToUpperInvariant();
        var channel = ResolveChannel(normalizedJur);

        long ptoFeeMinorUnits;
        if (string.Equals(normalizedType, "TRADEMARK", StringComparison.Ordinal))
        {
            ptoFeeMinorUnits = 52_500L; // $525.00
        }
        else if (string.Equals(normalizedJur, "US", StringComparison.Ordinal))
        {
            ptoFeeMinorUnits = normalizedWindow switch
            {
                "US-3.5YR" => 200_000L,  // $2,000.00
                "US-7.5YR" => 376_000L,  // $3,760.00
                "US-11.5YR" => 770_000L, // $7,700.00
                _ => 200_000L
            };
        }
        else if (channel == PtoChannel.API_REST)
        {
            ptoFeeMinorUnits = 120_000L; // $1,200.00
        }
        else
        {
            ptoFeeMinorUnits = 95_000L;  // $950.00
        }

        var agentFeeMinorUnits = channel == PtoChannel.LOCAL_AGENT
            ? DefaultLocalAgentFeeMinorUnits
            : 0L;

        return FeeBreakdown.Create(
            Money.Usd(ptoFeeMinorUnits),
            Money.Usd(agentFeeMinorUnits),
            Money.Usd(DefaultPlatformServiceFeeMinorUnits));
    }

    public static bool ExceedsTolerance(Money quotedTotalPassThrough, Money actualTotalPassThrough)
    {
        var diff = Math.Abs(actualTotalPassThrough.AmountMinorUnits - quotedTotalPassThrough.AmountMinorUnits);
        return diff > FeeVarianceToleranceMinorUnits;
    }
}
