namespace IpPlatform.Modules.Payments.Domain.Enums;

public enum DisbursementBatchRail
{
    NACHA_ACH,
    VIRTUAL_CARD
}

public enum DisbursementBatchStatus
{
    ASSEMBLING,
    GENERATED,
    UPLOADED_AWAITING_ACK,
    ACCEPTED_BY_BANK,
    PARTIALLY_SETTLED,
    SETTLED,
    REJECTED_SYNTAX
}

public enum DisbursementBatchItemStatus
{
    STAGED,
    UPLOADED,
    ACCEPTED,
    SETTLED,
    RETURNED,
    REJECTED
}
