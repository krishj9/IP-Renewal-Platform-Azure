using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

/// <summary>
/// Bank Positive Pay exception item with strict dual-control separation of duties on PAY overrides
/// and fail-closed pre-cutoff auto-RETURN (Golden Rule #1 — No Silent Payments).
/// </summary>
public sealed class PositivePayException : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid? PositivePayIssueId { get; private set; }
    public Guid? ExceptionTicketId { get; private set; }
    public string BankItemReference { get; private set; } = string.Empty;
    public PositivePayInstrumentKind InstrumentKind { get; private set; }
    public string PresentedSerialOrCompanyId { get; private set; } = string.Empty;
    public string PresentedPayeeName { get; private set; } = string.Empty;
    public Money PresentedAmount { get; private set; } = Money.Zero("USD");
    public string? IssuedPayeeName { get; private set; }
    public long? IssuedAmountMinorUnits { get; private set; }
    public string? IssueCreatedByActorId { get; private set; }
    public string MismatchReason { get; private set; } = string.Empty;
    public DateTimeOffset CutoffAtUtc { get; private set; }
    public PositivePayExceptionStatus Status { get; private set; }
    public PositivePayDecision? Decision { get; private set; }
    public string? DecidedByActorId { get; private set; }
    public string? DecisionNotes { get; private set; }
    public DateTimeOffset? DecidedAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }

    private PositivePayException()
    {
    }

    private PositivePayException(
        Guid id,
        Guid tenantId,
        Guid? positivePayIssueId,
        Guid? exceptionTicketId,
        string bankItemReference,
        PositivePayInstrumentKind instrumentKind,
        string presentedSerialOrCompanyId,
        string presentedPayeeName,
        Money presentedAmount,
        string? issuedPayeeName,
        long? issuedAmountMinorUnits,
        string? issueCreatedByActorId,
        string mismatchReason,
        DateTimeOffset cutoffAtUtc,
        DateTimeOffset createdAtUtc) : base(id)
    {
        TenantId = tenantId;
        PositivePayIssueId = positivePayIssueId;
        ExceptionTicketId = exceptionTicketId;
        BankItemReference = bankItemReference;
        InstrumentKind = instrumentKind;
        PresentedSerialOrCompanyId = presentedSerialOrCompanyId;
        PresentedPayeeName = presentedPayeeName;
        PresentedAmount = presentedAmount;
        IssuedPayeeName = issuedPayeeName;
        IssuedAmountMinorUnits = issuedAmountMinorUnits;
        IssueCreatedByActorId = issueCreatedByActorId;
        MismatchReason = mismatchReason;
        CutoffAtUtc = cutoffAtUtc;
        Status = PositivePayExceptionStatus.PENDING_DECISION;
        CreatedAtUtc = createdAtUtc;
    }

    public static PositivePayException Ingest(
        Guid tenantId,
        Guid? positivePayIssueId,
        Guid? exceptionTicketId,
        string bankItemReference,
        PositivePayInstrumentKind instrumentKind,
        string presentedSerialOrCompanyId,
        string presentedPayeeName,
        Money presentedAmount,
        string? issuedPayeeName,
        long? issuedAmountMinorUnits,
        string? issueCreatedByActorId,
        string mismatchReason,
        BankCutoffWindow cutoffWindow,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(bankItemReference))
        {
            throw new DomainException("INVALID_POSITIVE_PAY_EXCEPTION", "TenantId and BankItemReference are required.");
        }

        if (presentedAmount.AmountMinorUnits <= 0)
        {
            throw new DomainException("INVALID_PRESENTED_AMOUNT", "Presented amount must be positive.");
        }

        return new PositivePayException(
            Guid.CreateVersion7(),
            tenantId,
            positivePayIssueId,
            exceptionTicketId,
            bankItemReference.Trim(),
            instrumentKind,
            presentedSerialOrCompanyId.Trim().ToUpperInvariant(),
            presentedPayeeName.Trim(),
            presentedAmount,
            issuedPayeeName,
            issuedAmountMinorUnits,
            issueCreatedByActorId,
            mismatchReason.Trim().ToUpperInvariant(),
            cutoffWindow.CutoffAtUtc,
            nowUtc);
    }

    public void AttachTicket(Guid ticketId) => ExceptionTicketId = ticketId;

    public void DecidePay(string actorId, string actorRole, string? notes, DateTimeOffset nowUtc)
    {
        if (actorRole != Roles.FinanceApprover)
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Approving a Positive Pay PAY override strictly requires FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        EnsurePendingBeforeCutoff(nowUtc);

        if (!string.IsNullOrWhiteSpace(IssueCreatedByActorId) &&
            string.Equals(IssueCreatedByActorId, actorId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                "SEPARATION_OF_DUTIES_VIOLATION",
                $"Actor '{actorId}' created the original Positive Pay issue and cannot approve a PAY override on the same item.",
                httpStatusCode: 409);
        }

        Status = PositivePayExceptionStatus.DECIDED_PAY;
        Decision = PositivePayDecision.PAY;
        DecidedByActorId = actorId.Trim();
        DecisionNotes = string.IsNullOrWhiteSpace(notes) ? "Approved PAY override by Finance Approver." : notes.Trim();
        DecidedAtUtc = nowUtc;
    }

    public void DecideReturn(string actorId, string actorRole, string? notes, DateTimeOffset nowUtc)
    {
        if (actorRole is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Deciding Positive Pay RETURN requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        EnsurePendingBeforeCutoff(nowUtc);

        Status = PositivePayExceptionStatus.DECIDED_RETURN;
        Decision = PositivePayDecision.RETURN;
        DecidedByActorId = actorId.Trim();
        DecisionNotes = string.IsNullOrWhiteSpace(notes) ? "Dishonored/returned item to presenting bank." : notes.Trim();
        DecidedAtUtc = nowUtc;
    }

    public bool TryAutoReturnAtCutoff(DateTimeOffset nowUtc)
    {
        if (Status != PositivePayExceptionStatus.PENDING_DECISION)
        {
            return false;
        }

        var window = BankCutoffWindow.Create(CutoffAtUtc);
        if (!window.IsPastAutoDefault(nowUtc))
        {
            return false;
        }

        Status = PositivePayExceptionStatus.AUTO_RETURNED_AT_CUTOFF;
        Decision = PositivePayDecision.RETURN;
        DecidedByActorId = "system-positive-pay-cutoff-watchdog";
        DecisionNotes = "FAIL_CLOSED_CUTOFF_DEFAULT: Auto-returned 15 minutes prior to bank cutoff (Golden Rule #1).";
        DecidedAtUtc = nowUtc;
        return true;
    }

    private void EnsurePendingBeforeCutoff(DateTimeOffset nowUtc)
    {
        if (Status != PositivePayExceptionStatus.PENDING_DECISION)
        {
            throw new DomainException(
                "POSITIVE_PAY_ALREADY_DECIDED",
                $"Positive Pay exception is already in status '{Status}'.",
                httpStatusCode: 409);
        }

        if (BankCutoffWindow.Create(CutoffAtUtc).IsExpired(nowUtc))
        {
            throw new DomainException(
                "POSITIVE_PAY_CUTOFF_PASSED",
                $"Bank cutoff time ({CutoffAtUtc:O}) has already passed.",
                httpStatusCode: 409);
        }
    }
}
