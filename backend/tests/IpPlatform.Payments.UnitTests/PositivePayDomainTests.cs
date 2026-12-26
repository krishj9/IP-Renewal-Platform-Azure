using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Payments.UnitTests;

public sealed class PositivePayDomainTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 26, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DecidePay_BlocksPlatformOpsWith403_AndBlocksSameActorCreatorWith409()
    {
        var cutoff = BankCutoffWindow.Create(BaseNow.AddHours(5));
        var exRecord = PositivePayException.Ingest(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            null,
            "BK-PP-001",
            PositivePayInstrumentKind.CHECK,
            "0000104821",
            "ALTERED PAYEE LLC",
            Money.Usd(175_000),
            "USPTO DIRECTOR OF PATENTS",
            175_000L,
            issueCreatedByActorId: "fin-creator-1",
            "PAYEE_NAME_MISMATCH",
            cutoff,
            BaseNow);

        // PLATFORM_OPS cannot approve PAY override -> 403
        var opsEx = Assert.Throws<DomainException>(() =>
            exRecord.DecidePay("ops-1", Roles.PlatformOps, "Override", BaseNow.AddMinutes(10)));
        Assert.Equal("FORBIDDEN_ROLE", opsEx.Code);
        Assert.Equal(403, opsEx.HttpStatusCode);

        // Same actor who created the issue cannot approve PAY override -> 409 SEPARATION_OF_DUTIES_VIOLATION
        var sodEx = Assert.Throws<DomainException>(() =>
            exRecord.DecidePay("fin-creator-1", Roles.FinanceApprover, "Self-override", BaseNow.AddMinutes(10)));
        Assert.Equal("SEPARATION_OF_DUTIES_VIOLATION", sodEx.Code);
        Assert.Equal(409, sodEx.HttpStatusCode);

        // Distinct FINANCE_APPROVER can approve before cutoff
        exRecord.DecidePay("fin-approver-2", Roles.FinanceApprover, "Verified payee rename.", BaseNow.AddMinutes(15));
        Assert.Equal(PositivePayExceptionStatus.DECIDED_PAY, exRecord.Status);
        Assert.Equal(PositivePayDecision.PAY, exRecord.Decision);
    }

    [Fact]
    public void TryAutoReturnAtCutoff_FailsClosedAtTMinus15Minutes()
    {
        var cutoffAt = BaseNow.AddHours(2); // 16:00Z -> Auto-return at 15:45Z
        var exRecord = PositivePayException.Ingest(
            Guid.CreateVersion7(),
            null,
            null,
            "BK-PP-002",
            PositivePayInstrumentKind.ACH_DEBIT_RULE,
            "9988776655",
            "ROGUE DEBIT CORP",
            Money.Usd(395_000),
            null,
            null,
            null,
            "UNAUTHORIZED_ACH_COMPANY_ID",
            BankCutoffWindow.Create(cutoffAt),
            BaseNow);

        // At T-16m (15:44Z): still pending
        Assert.False(exRecord.TryAutoReturnAtCutoff(cutoffAt.AddMinutes(-16)));
        Assert.Equal(PositivePayExceptionStatus.PENDING_DECISION, exRecord.Status);

        // At T-14m (15:46Z): fail-closed AUTO_RETURNED_AT_CUTOFF (Golden Rule #1)
        Assert.True(exRecord.TryAutoReturnAtCutoff(cutoffAt.AddMinutes(-14)));
        Assert.Equal(PositivePayExceptionStatus.AUTO_RETURNED_AT_CUTOFF, exRecord.Status);
        Assert.Equal(PositivePayDecision.RETURN, exRecord.Decision);
    }
}
