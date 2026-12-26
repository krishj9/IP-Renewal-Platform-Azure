namespace IpPlatform.Modules.Payments.Domain.Enums;

public enum PositivePayInstrumentKind
{
    CHECK,
    ACH_DEBIT_RULE
}

public enum PositivePayIssueStatus
{
    STAGED,
    TRANSMITTED,
    MATCHED_PAID,
    VOIDED
}

public enum PositivePayExceptionStatus
{
    PENDING_DECISION,
    DECIDED_PAY,
    DECIDED_RETURN,
    AUTO_RETURNED_AT_CUTOFF
}

public enum PositivePayDecision
{
    PAY,
    RETURN
}
