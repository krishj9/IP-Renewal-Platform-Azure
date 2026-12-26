namespace IpPlatform.Modules.Payments.Domain.Enums;

public enum RenewalOrderStatus
{
    ESTIMATED,
    INSTRUCTED_PAY,
    INSTRUCTED_LAPSE,
    APPROVED,
    DISPATCHED,
    AWAITING_CONFIRMATION,
    CONFIRMED_PAID,
    EXCEPTION
}

public enum RenewalInstructionDecision
{
    PAY,
    LAPSE
}

public enum PtoChannel
{
    API_REST,
    BULK_CSV,
    LOCAL_AGENT
}

public enum PtoTransactionStatus
{
    SUBMITTED,
    AWAITING_CONFIRMATION,
    CONFIRMED,
    FAILED,
    TIMED_OUT,
    FEE_VARIANCE
}

public enum MockPtoMode
{
    SUCCESS,
    TIMEOUT,
    HTTP_500,
    INSUFFICIENT_FUNDS,
    PARTIAL_FAIL,
    FEE_VARIANCE
}

public enum RenewalInvoiceLineCategory
{
    PLATFORM_SERVICE_FEE,
    PASS_THROUGH_PTO_FEE,
    PASS_THROUGH_AGENT_FEE
}

public enum RenewalInvoiceStatus
{
    ISSUED,
    PAID,
    VOID
}

public enum ExceptionResolutionAction
{
    CONTROLLED_RETRY,
    APPROVE_FEE_VARIANCE,
    MANUAL_RECEIPT
}
