using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.Events;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

public sealed class RenewalOrder : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid DocketEventId { get; private set; }
    public Guid AssetId { get; private set; }
    public string AssetType { get; private set; } = string.Empty;
    public string JurisdictionCode { get; private set; } = string.Empty;
    public string WindowLabel { get; private set; } = string.Empty;
    public DateOnly DueDate { get; private set; }
    public DateOnly GraceEndDate { get; private set; }
    public PtoChannel Channel { get; private set; }

    public Money QuotedPtoFee { get; private set; } = Money.Zero("USD");
    public Money QuotedAgentFee { get; private set; } = Money.Zero("USD");
    public Money QuotedServiceFee { get; private set; } = Money.Zero("USD");

    public long? ActualPtoFeeMinorUnits { get; private set; }
    public long? ActualAgentFeeMinorUnits { get; private set; }

    public RenewalOrderStatus Status { get; private set; }
    public CashReconciliationStatus CashReconciliationStatus { get; private set; } = CashReconciliationStatus.UNRECONCILED;
    public int AttemptCount { get; private set; }
    public string? InstructedByActorId { get; private set; }
    public DateTimeOffset? InstructedAtUtc { get; private set; }
    public string? ApprovedByActorId { get; private set; }
    public DateTimeOffset? ApprovedAtUtc { get; private set; }
    public Guid? ConfirmedReceiptDocumentId { get; private set; }
    public string? ExternalReceiptReference { get; private set; }
    public DateTimeOffset? ConfirmedAtUtc { get; private set; }
    public string? LastExceptionReason { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public FeeBreakdown QuotedFees => FeeBreakdown.Create(QuotedPtoFee, QuotedAgentFee, QuotedServiceFee);

    public Money ActualPtoFeeOrQuoted => ActualPtoFeeMinorUnits.HasValue
        ? Money.FromMinorUnits(ActualPtoFeeMinorUnits.Value, QuotedPtoFee.Currency)
        : QuotedPtoFee;

    public Money ActualAgentFeeOrQuoted => ActualAgentFeeMinorUnits.HasValue
        ? Money.FromMinorUnits(ActualAgentFeeMinorUnits.Value, QuotedAgentFee.Currency)
        : QuotedAgentFee;

    private RenewalOrder()
    {
    }

    private RenewalOrder(
        Guid id,
        Guid tenantId,
        Guid docketEventId,
        Guid assetId,
        string assetType,
        string jurisdictionCode,
        string windowLabel,
        DateOnly dueDate,
        DateOnly graceEndDate,
        PtoChannel channel,
        FeeBreakdown quotedFees,
        DateTimeOffset nowUtc) : base(id)
    {
        TenantId = tenantId;
        DocketEventId = docketEventId;
        AssetId = assetId;
        AssetType = assetType;
        JurisdictionCode = jurisdictionCode;
        WindowLabel = windowLabel;
        DueDate = dueDate;
        GraceEndDate = graceEndDate;
        Channel = channel;
        QuotedPtoFee = quotedFees.OfficialPtoFee;
        QuotedAgentFee = quotedFees.LocalAgentFee;
        QuotedServiceFee = quotedFees.PlatformServiceFee;
        Status = RenewalOrderStatus.ESTIMATED;
        AttemptCount = 0;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public static RenewalOrder CreateEstimated(
        Guid tenantId,
        Guid docketEventId,
        Guid assetId,
        string assetType,
        string jurisdictionCode,
        string windowLabel,
        DateOnly dueDate,
        DateOnly graceEndDate,
        PtoChannel channel,
        FeeBreakdown quotedFees,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        if (docketEventId == Guid.Empty || assetId == Guid.Empty)
        {
            throw new DomainException("INVALID_DOCKET_REFERENCE", "DocketEventId and AssetId are required.");
        }

        ArgumentNullException.ThrowIfNull(quotedFees);

        var order = new RenewalOrder(
            Guid.CreateVersion7(),
            tenantId,
            docketEventId,
            assetId,
            assetType.Trim().ToUpperInvariant(),
            jurisdictionCode.Trim().ToUpperInvariant(),
            windowLabel.Trim().ToUpperInvariant(),
            dueDate,
            graceEndDate,
            channel,
            quotedFees,
            nowUtc);

        order.RaiseDomainEvent(new RenewalOrderCreatedDomainEvent(
            Guid.CreateVersion7(),
            nowUtc,
            order.TenantId,
            order.Id,
            order.DocketEventId,
            order.Channel,
            quotedFees.Total.AmountMinorUnits));

        return order;
    }

    public void Instruct(RenewalInstructionDecision decision, string actorId, DateTimeOffset nowUtc)
    {
        if (Status != RenewalOrderStatus.ESTIMATED)
        {
            throw new DomainException(
                "INVALID_ORDER_STATE",
                $"Cannot record instruction when order is in state '{Status}'. Expected 'ESTIMATED'.",
                httpStatusCode: 409);
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Actor ID is required.");
        }

        Status = decision == RenewalInstructionDecision.PAY
            ? RenewalOrderStatus.INSTRUCTED_PAY
            : RenewalOrderStatus.INSTRUCTED_LAPSE;
        InstructedByActorId = actorId.Trim();
        InstructedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// Golden Rule #1 (No Silent Payments): Finance approval is strictly rejected unless the
    /// IP Manager has explicitly instructed PAY.
    /// </summary>
    public void Approve(string financeActorId, DateTimeOffset nowUtc)
    {
        if (Status != RenewalOrderStatus.INSTRUCTED_PAY)
        {
            throw new DomainException(
                "FINANCE_APPROVAL_PRECONDITION_FAILED",
                $"Order must be in 'INSTRUCTED_PAY' before Finance approval. Current state: '{Status}'.",
                httpStatusCode: 409);
        }

        if (string.IsNullOrWhiteSpace(financeActorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Finance approver actor ID is required.");
        }

        Status = RenewalOrderStatus.APPROVED;
        ApprovedByActorId = financeActorId.Trim();
        ApprovedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;

        RaiseDomainEvent(new RenewalApprovedDomainEvent(
            Guid.CreateVersion7(),
            nowUtc,
            TenantId,
            Id,
            ApprovedByActorId));
    }

    /// <summary>
    /// Golden Rule #1 + #3: Dispatch is forbidden unless APPROVED (never from ESTIMATED or INSTRUCTED_PAY).
    /// Increments attempt counter and mints a unique IdempotencyKey.
    /// </summary>
    public IdempotencyKey MarkDispatched(DateTimeOffset nowUtc)
    {
        if (Status != RenewalOrderStatus.APPROVED)
        {
            throw new DomainException(
                "DISPATCH_REQUIRES_APPROVAL",
                $"Outbound PTO dispatch is forbidden in state '{Status}'. Finance approval ('APPROVED') is mandatory.",
                httpStatusCode: 409);
        }

        AttemptCount++;
        Status = RenewalOrderStatus.DISPATCHED;
        LastExceptionReason = null;
        UpdatedAtUtc = nowUtc;

        return IdempotencyKey.Create(Id, AttemptCount);
    }

    public void MarkAwaitingConfirmation(string? note, DateTimeOffset nowUtc)
    {
        if (Status is not (RenewalOrderStatus.DISPATCHED or RenewalOrderStatus.AWAITING_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_ORDER_STATE",
                $"Cannot transition to AWAITING_CONFIRMATION from '{Status}'.",
                httpStatusCode: 409);
        }

        Status = RenewalOrderStatus.AWAITING_CONFIRMATION;
        if (!string.IsNullOrWhiteSpace(note))
        {
            LastExceptionReason = Truncate(note, 500);
        }

        UpdatedAtUtc = nowUtc;
    }

    public void MarkException(
        string reason,
        Money? actualPtoFee,
        Money? actualAgentFee,
        DateTimeOffset nowUtc)
    {
        if (Status is not (RenewalOrderStatus.DISPATCHED or RenewalOrderStatus.AWAITING_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_ORDER_STATE",
                $"Cannot transition to EXCEPTION from '{Status}'.",
                httpStatusCode: 409);
        }

        if (actualPtoFee is not null)
        {
            ActualPtoFeeMinorUnits = actualPtoFee.AmountMinorUnits;
        }

        if (actualAgentFee is not null)
        {
            ActualAgentFeeMinorUnits = actualAgentFee.AmountMinorUnits;
        }

        Status = RenewalOrderStatus.EXCEPTION;
        LastExceptionReason = Truncate(reason, 500);
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// Golden Rule #2 ("Sent" is not "Paid"): Only receipt reconciliation with a verified
    /// Receipt PDF document ID and external reference can transition to CONFIRMED_PAID.
    /// </summary>
    public void ConfirmPaid(
        Guid receiptDocumentId,
        string externalReceiptReference,
        Money actualPtoFee,
        Money actualAgentFee,
        DateTimeOffset nowUtc)
    {
        if (Status is not (RenewalOrderStatus.DISPATCHED or RenewalOrderStatus.AWAITING_CONFIRMATION or RenewalOrderStatus.EXCEPTION))
        {
            throw new DomainException(
                "INVALID_CONFIRMATION_STATE",
                $"Cannot mark CONFIRMED_PAID from '{Status}'. Order must be dispatched and reconciled.",
                httpStatusCode: 409);
        }

        if (receiptDocumentId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_RECEIPT_DOCUMENT",
                "A stored Receipt PDF document ID is required before marking CONFIRMED_PAID.");
        }

        if (string.IsNullOrWhiteSpace(externalReceiptReference))
        {
            throw new DomainException(
                "MISSING_RECEIPT_REFERENCE",
                "An official external PTO/Agent receipt reference is required before marking CONFIRMED_PAID.");
        }

        ArgumentNullException.ThrowIfNull(actualPtoFee);
        ArgumentNullException.ThrowIfNull(actualAgentFee);

        ActualPtoFeeMinorUnits = actualPtoFee.AmountMinorUnits;
        ActualAgentFeeMinorUnits = actualAgentFee.AmountMinorUnits;
        ConfirmedReceiptDocumentId = receiptDocumentId;
        ExternalReceiptReference = externalReceiptReference.Trim();
        ConfirmedAtUtc = nowUtc;
        Status = RenewalOrderStatus.CONFIRMED_PAID;
        CashReconciliationStatus = CashReconciliationStatus.RECEIPT_VERIFIED_AWAITING_BAI2;
        LastExceptionReason = null;
        UpdatedAtUtc = nowUtc;

        RaiseDomainEvent(new RenewalConfirmedDomainEvent(
            Guid.CreateVersion7(),
            nowUtc,
            TenantId,
            Id,
            DocketEventId,
            AssetId,
            receiptDocumentId));
    }

    /// <summary>
    /// Golden Rule #3: Only an explicit Platform Ops controlled retry can re-arm an EXCEPTION
    /// (or timed-out AWAITING_CONFIRMATION) order for dispatch with a new IdempotencyKey.
    /// </summary>
    public void PrepareControlledRetry(string opsActorId, DateTimeOffset nowUtc)
    {
        if (Status is not (RenewalOrderStatus.EXCEPTION or RenewalOrderStatus.AWAITING_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_RETRY_STATE",
                $"Controlled retry is only allowed from EXCEPTION or AWAITING_CONFIRMATION. Current state: '{Status}'.",
                httpStatusCode: 409);
        }

        if (string.IsNullOrWhiteSpace(opsActorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Ops actor ID is required for controlled retry.");
        }

        Status = RenewalOrderStatus.APPROVED;
        LastExceptionReason = null;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// Slice 8 3-Way Reconciliation invariant: an order reaches treasury-final CASH_RECONCILED
    /// only when Leg 1 (Approved Obligation), Leg 2 (BAI2 16 Bank Settlement), and Leg 3 (Stored Receipt PDF) are all verified.
    /// </summary>
    public void MarkCashReconciled(DateTimeOffset nowUtc)
    {
        if (Status != RenewalOrderStatus.CONFIRMED_PAID || !ConfirmedReceiptDocumentId.HasValue)
        {
            throw new DomainException(
                "THREE_WAY_LEG3_RECEIPT_REQUIRED",
                "Cannot mark order CASH_RECONCILED before Leg 3 PTO Receipt PDF is confirmed.",
                httpStatusCode: 409);
        }

        CashReconciliationStatus = CashReconciliationStatus.CASH_RECONCILED;
        UpdatedAtUtc = nowUtc;
    }

    public void MarkCashVarianceException(string reason, DateTimeOffset nowUtc)
    {
        CashReconciliationStatus = CashReconciliationStatus.CASH_VARIANCE_EXCEPTION;
        LastExceptionReason = Truncate(reason, 500);
        UpdatedAtUtc = nowUtc;
    }

    private static string Truncate(string value, int maxLen)
    {
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }
}
