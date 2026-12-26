namespace IpPlatform.Modules.Payments.Domain.Enums;

public enum PaymentInstrumentType
{
    CARD,
    BANK_ACH
}

public enum InstrumentVerificationStatus
{
    UNVERIFIED,
    MICRO_DEPOSITS_SENT,
    VERIFIED,
    VERIFICATION_LOCKED,
    DEBIT_FILTER_BLOCKED,
    INVALIDATED
}

public enum PaymentRail
{
    CREDIT_CARD_API,
    VIRTUAL_CARD_BATCH,
    ACH_API,
    ACH_NACHA_SFTP
}

public enum PaymentDirection
{
    INBOUND_COLLECTION,
    OUTBOUND_DISBURSEMENT
}

public enum PaymentInstructionStatus
{
    CREATED,
    AUTHORIZING,
    AUTHORIZED,
    CAPTURING,
    CAPTURED,
    VOIDED,
    DECLINED,
    DISPUTED,
    QUEUED,
    ACCEPTED_BY_ODFI,
    SETTLED_PROVISIONAL,
    FINALIZED,
    RETURNED,
    AWAITING_GATEWAY_CONFIRMATION,
    FAILED_UNCONFIRMED
}

public enum PaymentAttemptPhase
{
    AUTH,
    CAPTURE,
    VOID,
    ACH_SUBMIT,
    STATUS_INQUIRY
}

public enum PaymentAttemptOutcome
{
    AUTHORIZED_REQUIRES_CAPTURE,
    CAPTURED_PROVISIONAL,
    ACCEPTED_PENDING_SETTLEMENT,
    AWAITING_GATEWAY_CONFIRMATION,
    VOIDED,
    DECLINED_SOFT,
    DECLINED_HARD,
    RETURNED
}

public enum MockRailMode
{
    SUCCESS,
    SOFT_DECLINE,
    HARD_DECLINE,
    TIMEOUT,
    CHARGEBACK,
    SUCCESS_T1,
    RETURN_R01,
    RETURN_R02,
    RETURN_R29,
    NOC_C01
}
