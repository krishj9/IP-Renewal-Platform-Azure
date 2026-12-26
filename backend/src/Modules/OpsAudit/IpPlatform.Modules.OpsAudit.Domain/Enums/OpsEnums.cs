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
    AGENT_DELAY
}
