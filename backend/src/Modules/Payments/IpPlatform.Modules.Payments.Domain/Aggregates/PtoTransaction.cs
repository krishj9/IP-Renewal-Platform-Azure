using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

public sealed class PtoTransaction : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid RenewalOrderId { get; private set; }
    public PtoChannel Channel { get; private set; }
    public IdempotencyKey IdempotencyKey { get; private set; } = null!;
    public int AttemptNumber { get; private set; }
    public string? BatchId { get; private set; }
    public PtoTransactionStatus Status { get; private set; }
    public string? ExternalReference { get; private set; }
    public Guid? ReceiptDocumentId { get; private set; }
    public long? ActualPtoFeeMinorUnits { get; private set; }
    public long? ActualAgentFeeMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string? FailureCode { get; private set; }
    public string? FailureDetail { get; private set; }
    public DateTimeOffset SubmittedAtUtc { get; private set; }
    public DateTimeOffset? ReconciledAtUtc { get; private set; }

    private PtoTransaction()
    {
    }

    private PtoTransaction(
        Guid id,
        Guid tenantId,
        Guid renewalOrderId,
        PtoChannel channel,
        IdempotencyKey idempotencyKey,
        int attemptNumber,
        string? batchId,
        string currency,
        DateTimeOffset submittedAtUtc) : base(id)
    {
        TenantId = tenantId;
        RenewalOrderId = renewalOrderId;
        Channel = channel;
        IdempotencyKey = idempotencyKey;
        AttemptNumber = attemptNumber;
        BatchId = batchId;
        Status = PtoTransactionStatus.SUBMITTED;
        Currency = currency;
        SubmittedAtUtc = submittedAtUtc;
    }

    public static PtoTransaction CreateSubmitted(
        Guid tenantId,
        Guid renewalOrderId,
        PtoChannel channel,
        IdempotencyKey idempotencyKey,
        int attemptNumber,
        string? batchId,
        string currency,
        DateTimeOffset submittedAtUtc)
    {
        if (tenantId == Guid.Empty || renewalOrderId == Guid.Empty)
        {
            throw new DomainException("INVALID_TRANSACTION_REF", "TenantId and RenewalOrderId are required.");
        }

        ArgumentNullException.ThrowIfNull(idempotencyKey);

        return new PtoTransaction(
            Guid.CreateVersion7(),
            tenantId,
            renewalOrderId,
            channel,
            idempotencyKey,
            attemptNumber,
            batchId,
            currency.Trim().ToUpperInvariant(),
            submittedAtUtc);
    }

    public void MarkAwaitingConfirmation(string? externalReference, string? detail)
    {
        Status = PtoTransactionStatus.AWAITING_CONFIRMATION;
        ExternalReference = externalReference;
        FailureDetail = detail;
    }

    public void MarkTimedOut(string detail)
    {
        Status = PtoTransactionStatus.TIMED_OUT;
        FailureCode = "PAYMENT_TIMEOUT";
        FailureDetail = detail;
    }

    public void MarkFeeVariance(string? externalReference, Money actualPtoFee, Money actualAgentFee, string detail)
    {
        Status = PtoTransactionStatus.FEE_VARIANCE;
        ExternalReference = externalReference;
        ActualPtoFeeMinorUnits = actualPtoFee.AmountMinorUnits;
        ActualAgentFeeMinorUnits = actualAgentFee.AmountMinorUnits;
        FailureCode = "FEE_VARIANCE";
        FailureDetail = detail;
    }

    public void MarkFailed(string failureCode, string detail)
    {
        Status = PtoTransactionStatus.FAILED;
        FailureCode = failureCode;
        FailureDetail = detail;
    }

    public void MarkConfirmed(
        string externalReference,
        Guid receiptDocumentId,
        Money actualPtoFee,
        Money actualAgentFee,
        DateTimeOffset reconciledAtUtc)
    {
        Status = PtoTransactionStatus.CONFIRMED;
        ExternalReference = externalReference.Trim();
        ReceiptDocumentId = receiptDocumentId;
        ActualPtoFeeMinorUnits = actualPtoFee.AmountMinorUnits;
        ActualAgentFeeMinorUnits = actualAgentFee.AmountMinorUnits;
        FailureCode = null;
        FailureDetail = null;
        ReconciledAtUtc = reconciledAtUtc;
    }
}
