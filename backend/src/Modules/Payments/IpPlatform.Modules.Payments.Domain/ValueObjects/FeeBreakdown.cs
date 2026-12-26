using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Payments.Domain.ValueObjects;

public sealed record FeeBreakdown
{
    public Money OfficialPtoFee { get; } = Money.Zero("USD");
    public Money LocalAgentFee { get; } = Money.Zero("USD");
    public Money PlatformServiceFee { get; } = Money.Zero("USD");

    public Money Total => OfficialPtoFee + LocalAgentFee + PlatformServiceFee;

    private FeeBreakdown()
    {
    }

    private FeeBreakdown(Money officialPtoFee, Money localAgentFee, Money platformServiceFee)
    {
        OfficialPtoFee = officialPtoFee;
        LocalAgentFee = localAgentFee;
        PlatformServiceFee = platformServiceFee;
    }

    public static FeeBreakdown Create(Money officialPtoFee, Money localAgentFee, Money platformServiceFee)
    {
        ArgumentNullException.ThrowIfNull(officialPtoFee);
        ArgumentNullException.ThrowIfNull(localAgentFee);
        ArgumentNullException.ThrowIfNull(platformServiceFee);

        // Enforce matching currency across all components via Money +
        _ = officialPtoFee + localAgentFee + platformServiceFee;

        return new FeeBreakdown(officialPtoFee, localAgentFee, platformServiceFee);
    }
}
