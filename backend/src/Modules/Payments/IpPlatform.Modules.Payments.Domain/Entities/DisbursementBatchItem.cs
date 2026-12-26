using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Entities;

public sealed class DisbursementBatchItem : Entity<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid BatchId { get; private set; }
    public Guid? PaymentInstructionId { get; private set; }
    public Guid RenewalOrderId { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string TraceNumber { get; private set; } = string.Empty;
    public int SequenceNumber { get; private set; }
    public Money Amount { get; private set; } = Money.Zero("USD");
    public DisbursementBatchItemStatus Status { get; private set; }
    public string? ReturnCode { get; private set; }
    public string? Detail { get; private set; }

    private DisbursementBatchItem()
    {
    }

    private DisbursementBatchItem(
        Guid id,
        Guid tenantId,
        Guid batchId,
        Guid? paymentInstructionId,
        Guid renewalOrderId,
        string idempotencyKey,
        string traceNumber,
        int sequenceNumber,
        Money amount) : base(id)
    {
        TenantId = tenantId;
        BatchId = batchId;
        PaymentInstructionId = paymentInstructionId;
        RenewalOrderId = renewalOrderId;
        IdempotencyKey = idempotencyKey;
        TraceNumber = traceNumber;
        SequenceNumber = sequenceNumber;
        Amount = amount;
        Status = DisbursementBatchItemStatus.STAGED;
    }

    public static DisbursementBatchItem Create(
        Guid tenantId,
        Guid batchId,
        Guid? paymentInstructionId,
        Guid renewalOrderId,
        string idempotencyKey,
        string traceNumber,
        int sequenceNumber,
        Money amount)
    {
        if (tenantId == Guid.Empty || batchId == Guid.Empty || renewalOrderId == Guid.Empty)
        {
            throw new DomainException("INVALID_BATCH_ITEM", "TenantId, BatchId, and RenewalOrderId are required.");
        }

        if (amount.AmountMinorUnits <= 0)
        {
            throw new DomainException("INVALID_BATCH_ITEM_AMOUNT", "Batch item amount must be positive.");
        }

        return new DisbursementBatchItem(
            Guid.CreateVersion7(),
            tenantId,
            batchId,
            paymentInstructionId,
            renewalOrderId,
            idempotencyKey.Trim(),
            traceNumber.Trim(),
            sequenceNumber,
            amount);
    }

    public void MarkUploaded() => Status = DisbursementBatchItemStatus.UPLOADED;

    public void MarkAccepted()
    {
        if (Status is DisbursementBatchItemStatus.UPLOADED or DisbursementBatchItemStatus.STAGED)
        {
            Status = DisbursementBatchItemStatus.ACCEPTED;
        }
    }

    public void MarkRejected(string reason)
    {
        Status = DisbursementBatchItemStatus.REJECTED;
        Detail = reason;
    }

    public void MarkSettled(string? detail = null)
    {
        Status = DisbursementBatchItemStatus.SETTLED;
        Detail = detail ?? "Settled cleanly by bank settlement report.";
    }

    public void MarkReturned(string returnCode, string detail)
    {
        Status = DisbursementBatchItemStatus.RETURNED;
        ReturnCode = returnCode.Trim().ToUpperInvariant();
        Detail = detail.Trim();
    }
}
