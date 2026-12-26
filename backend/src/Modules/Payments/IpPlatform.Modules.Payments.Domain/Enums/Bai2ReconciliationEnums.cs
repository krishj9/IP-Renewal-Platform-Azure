namespace IpPlatform.Modules.Payments.Domain.Enums;

public enum CashReconciliationStatus
{
    UNRECONCILED,
    RECEIPT_VERIFIED_AWAITING_BAI2,
    CASH_RECONCILED,
    CASH_VARIANCE_EXCEPTION
}

public enum Bai2TransactionDirection
{
    CREDIT,
    DEBIT
}

public enum Bai2LineMatchStatus
{
    UNMATCHED,
    MATCHED_EXACT_3WAY,
    MATCHED_BATCH_3WAY,
    MATCHED_WITH_TOLERANCE_VARIANCE,
    ROUTED_TO_SUSPENSE
}

public enum SuspenseEntryType
{
    SUSPENSE_UNAPPLIED_CREDIT,
    SUSPENSE_UNEXPLAINED_DEBIT,
    SUSPENSE_VARIANCE_HOLD
}

public enum SuspenseEntryStatus
{
    OPEN,
    ALLOCATED,
    WRITTEN_OFF
}
