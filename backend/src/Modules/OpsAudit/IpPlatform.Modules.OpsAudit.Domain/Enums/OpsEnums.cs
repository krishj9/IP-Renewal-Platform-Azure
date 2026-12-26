namespace IpPlatform.Modules.OpsAudit.Domain.Enums;

public enum SlaPriority
{
    CRITICAL = 1,
    HIGH = 2,
    MEDIUM = 3,
    LOW = 4
}

public enum ExceptionStatus
{
    OPEN = 1,
    RESOLVED = 2
}

public enum ExceptionCategory
{
    PAYMENT_TIMEOUT,
    HTTP_ERROR,
    INSUFFICIENT_FUNDS,
    PARTIAL_BATCH_FAILURE,
    FEE_VARIANCE,
    AGENT_DELAY,
    CARD_DECLINE_HARD,
    CARD_DECLINE_SOFT,
    CARD_CHARGEBACK,
    ACH_RETURN_R01,
    ACH_RETURN_R02,
    ACH_RETURN_INVALID_ACCOUNT,
    ACH_DEBIT_FILTER_R29,
    ACH_NOC_RECEIVED,
    PAYMENT_RAIL_TIMEOUT
}
