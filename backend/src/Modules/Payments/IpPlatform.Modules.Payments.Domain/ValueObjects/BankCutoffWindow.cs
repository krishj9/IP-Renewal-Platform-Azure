using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Payments.Domain.ValueObjects;

/// <summary>
/// Bank Positive Pay daily decision deadline with fail-closed T-15m automatic RETURN guard.
/// </summary>
public sealed record BankCutoffWindow
{
    public static readonly TimeSpan PreCutoffAutoReturnMargin = TimeSpan.FromMinutes(15);

    public DateTimeOffset CutoffAtUtc { get; }
    public DateTimeOffset AutoDefaultReturnAtUtc => CutoffAtUtc - PreCutoffAutoReturnMargin;

    private BankCutoffWindow()
    {
    }

    private BankCutoffWindow(DateTimeOffset cutoffAtUtc)
    {
        CutoffAtUtc = cutoffAtUtc;
    }

    public static BankCutoffWindow Create(DateTimeOffset cutoffAtUtc)
    {
        if (cutoffAtUtc == default)
        {
            throw new DomainException("INVALID_CUTOFF_TIME", "Bank cutoff timestamp is required.");
        }

        return new BankCutoffWindow(cutoffAtUtc);
    }

    public bool IsPastAutoDefault(DateTimeOffset nowUtc) => nowUtc >= AutoDefaultReturnAtUtc;
    public bool IsExpired(DateTimeOffset nowUtc) => nowUtc >= CutoffAtUtc;
}
