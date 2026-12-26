using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

/// <summary>
/// Orchestrates Credit Card REST API (Auth -> Capture / Dispute) and Corporate ACH REST API
/// (CCD/CTX -> T+1/T+2 Settlement / Return Codes) while strictly enforcing Golden Rules #1–#5.
/// </summary>
public sealed class PaymentInstruction : AggregateRoot<Guid>
{
    /// <summary>
    /// Per NACHA operating rules, an R01 (Insufficient Funds) entry may be re-initiated at most twice
    /// (3 total attempts including the initial submission).
    /// </summary>
    public const int MaxAchR01Retries = 2;

    private readonly List<PaymentRailAttempt> _attempts = [];

    public Guid TenantId { get; private set; }
    public Guid? RenewalOrderId { get; private set; }
    public Guid? InvoiceId { get; private set; }
    public string? InvoiceKind { get; private set; }
    public Guid InstrumentId { get; private set; }
    public PaymentRail Rail { get; private set; }
    public PaymentDirection Direction { get; private set; }
    public string? SecCode { get; private set; }
    public Money Amount { get; private set; } = Money.Zero("USD");
    public PaymentInstructionStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public string? ExternalTransactionId { get; private set; }
    public DateTimeOffset? AuthExpiresAtUtc { get; private set; }
    public string? ReturnOrDeclineCode { get; private set; }
    public string? LastDetail { get; private set; }
    public long? DisputeFeeMinorUnits { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public IReadOnlyCollection<PaymentRailAttempt> Attempts => _attempts.AsReadOnly();

    private PaymentInstruction()
    {
    }

    private PaymentInstruction(
        Guid id,
        Guid tenantId,
        Guid? renewalOrderId,
        Guid? invoiceId,
        string? invoiceKind,
        Guid instrumentId,
        PaymentRail rail,
        PaymentDirection direction,
        string? secCode,
        Money amount,
        DateTimeOffset nowUtc) : base(id)
    {
        TenantId = tenantId;
        RenewalOrderId = renewalOrderId;
        InvoiceId = invoiceId;
        InvoiceKind = invoiceKind;
        InstrumentId = instrumentId;
        Rail = rail;
        Direction = direction;
        SecCode = secCode;
        Amount = amount;
        Status = PaymentInstructionStatus.CREATED;
        AttemptCount = 0;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public static PaymentInstruction CreateForCard(
        Guid tenantId,
        Guid instrumentId,
        Guid? renewalOrderId,
        Guid? invoiceId,
        string? invoiceKind,
        PaymentDirection direction,
        Money amount,
        DateTimeOffset nowUtc)
    {
        ValidateCommonCreateArgs(tenantId, instrumentId, renewalOrderId, invoiceId, amount);

        return new PaymentInstruction(
            Guid.CreateVersion7(),
            tenantId,
            renewalOrderId,
            invoiceId,
            NormalizeInvoiceKind(invoiceId, invoiceKind),
            instrumentId,
            PaymentRail.CREDIT_CARD_API,
            direction,
            secCode: null,
            amount,
            nowUtc);
    }

    public static PaymentInstruction CreateForAch(
        Guid tenantId,
        Guid instrumentId,
        Guid? renewalOrderId,
        Guid? invoiceId,
        string? invoiceKind,
        PaymentDirection direction,
        AchSecCode secCode,
        Money amount,
        DateTimeOffset nowUtc)
    {
        ValidateCommonCreateArgs(tenantId, instrumentId, renewalOrderId, invoiceId, amount);
        ArgumentNullException.ThrowIfNull(secCode);

        return new PaymentInstruction(
            Guid.CreateVersion7(),
            tenantId,
            renewalOrderId,
            invoiceId,
            NormalizeInvoiceKind(invoiceId, invoiceKind),
            instrumentId,
            PaymentRail.ACH_API,
            direction,
            secCode.Value,
            amount,
            nowUtc);
    }

    public (IdempotencyKey Key, PaymentRailAttempt Attempt) BeginCardAuthorize(DateTimeOffset nowUtc)
    {
        if (Rail != PaymentRail.CREDIT_CARD_API)
        {
            throw new DomainException("INVALID_RAIL_OPERATION", "BeginCardAuthorize is valid only for CREDIT_CARD_API.", 409);
        }

        if (Status != PaymentInstructionStatus.CREATED)
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot authorize card payment from status '{Status}'.",
                httpStatusCode: 409);
        }

        AttemptCount++;
        var key = IdempotencyKey.CreateForPhase(Id, "AUTH", AttemptCount);
        var attempt = PaymentRailAttempt.Create(
            TenantId,
            Id,
            key,
            PaymentAttemptPhase.AUTH,
            AttemptCount,
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            processorFeeMinorUnits: null,
            networkReference: null,
            failureCode: null,
            failureDetail: null,
            nowUtc);

        _attempts.Add(attempt);
        Status = PaymentInstructionStatus.AUTHORIZING;
        UpdatedAtUtc = nowUtc;
        return (key, attempt);
    }

    public void MarkCardAuthorized(
        PaymentRailAttempt attempt,
        string externalTransactionId,
        string? networkAuthCode,
        DateTimeOffset authExpiresAtUtc,
        DateTimeOffset nowUtc)
    {
        if (Status is not (PaymentInstructionStatus.AUTHORIZING or PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot mark card AUTHORIZED from status '{Status}'.",
                httpStatusCode: 409);
        }

        attempt.UpdateOutcome(
            PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE,
            processorFeeMinorUnits: null,
            networkReference: networkAuthCode,
            failureCode: null,
            failureDetail: null);

        ExternalTransactionId = externalTransactionId;
        AuthExpiresAtUtc = authExpiresAtUtc;
        Status = PaymentInstructionStatus.AUTHORIZED;
        ReturnOrDeclineCode = null;
        LastDetail = "Card hold authorized; awaiting capture.";
        UpdatedAtUtc = nowUtc;
    }

    public (IdempotencyKey Key, PaymentRailAttempt Attempt) BeginCardCapture(DateTimeOffset nowUtc)
    {
        if (Rail != PaymentRail.CREDIT_CARD_API)
        {
            throw new DomainException("INVALID_RAIL_OPERATION", "BeginCardCapture is valid only for CREDIT_CARD_API.", 409);
        }

        if (Status != PaymentInstructionStatus.AUTHORIZED || string.IsNullOrWhiteSpace(ExternalTransactionId))
        {
            throw new DomainException(
                "CAPTURE_REQUIRES_AUTHORIZATION",
                $"Card capture requires AUTHORIZED status with an external transaction ID; current status is '{Status}'.",
                httpStatusCode: 409);
        }

        if (AuthExpiresAtUtc.HasValue && nowUtc >= AuthExpiresAtUtc.Value)
        {
            Status = PaymentInstructionStatus.VOIDED;
            LastDetail = "Card authorization hold expired before capture.";
            UpdatedAtUtc = nowUtc;
            throw new DomainException(
                "CARD_AUTHORIZATION_EXPIRED",
                "Card authorization hold has expired and cannot be captured.",
                httpStatusCode: 409);
        }

        var key = IdempotencyKey.CreateForPhase(Id, "CAPTURE", AttemptCount);
        var attempt = PaymentRailAttempt.Create(
            TenantId,
            Id,
            key,
            PaymentAttemptPhase.CAPTURE,
            AttemptCount,
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            processorFeeMinorUnits: null,
            networkReference: null,
            failureCode: null,
            failureDetail: null,
            nowUtc);

        _attempts.Add(attempt);
        Status = PaymentInstructionStatus.CAPTURING;
        UpdatedAtUtc = nowUtc;
        return (key, attempt);
    }

    public void MarkCardCaptured(
        string? externalTransactionId,
        long? processorFeeMinorUnits,
        string? networkReference,
        DateTimeOffset nowUtc)
    {
        if (Status == PaymentInstructionStatus.CAPTURED)
        {
            return;
        }

        if (Status is not (PaymentInstructionStatus.CAPTURING
            or PaymentInstructionStatus.AUTHORIZED
            or PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot mark card CAPTURED from status '{Status}'.",
                httpStatusCode: 409);
        }

        if (!string.IsNullOrWhiteSpace(externalTransactionId))
        {
            ExternalTransactionId = externalTransactionId;
        }

        var latestCapture = _attempts
            .OrderByDescending(a => a.OccurredAtUtc)
            .FirstOrDefault(a => a.Phase == PaymentAttemptPhase.CAPTURE);
        latestCapture?.UpdateOutcome(
            PaymentAttemptOutcome.CAPTURED_PROVISIONAL,
            processorFeeMinorUnits,
            networkReference,
            failureCode: null,
            failureDetail: null);

        Status = PaymentInstructionStatus.CAPTURED;
        ReturnOrDeclineCode = null;
        LastDetail = "Card payment captured and confirmed via gateway.";
        UpdatedAtUtc = nowUtc;
    }

    public (IdempotencyKey Key, PaymentRailAttempt Attempt) BeginAchSubmit(DateTimeOffset nowUtc)
    {
        if (Rail != PaymentRail.ACH_API)
        {
            throw new DomainException("INVALID_RAIL_OPERATION", "BeginAchSubmit is valid only for ACH_API.", 409);
        }

        if (string.Equals(ReturnOrDeclineCode, "R29", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                "ACH_R29_REINITIATION_FORBIDDEN",
                "NACHA rules prohibit re-originating an ACH entry returned with R29 without fresh corporate debit-filter authorization.",
                httpStatusCode: 409);
        }

        if (Status != PaymentInstructionStatus.CREATED)
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot submit ACH transfer from status '{Status}'.",
                httpStatusCode: 409);
        }

        if (AttemptCount >= MaxAchR01Retries + 1)
        {
            throw new DomainException(
                "NACHA_RETRY_LIMIT_EXCEEDED",
                $"ACH instruction has reached the NACHA maximum of {MaxAchR01Retries} re-initiation attempts (3 total attempts).",
                httpStatusCode: 409);
        }

        AttemptCount++;
        var key = IdempotencyKey.CreateForPhase(Id, "ACH", AttemptCount);
        var attempt = PaymentRailAttempt.Create(
            TenantId,
            Id,
            key,
            PaymentAttemptPhase.ACH_SUBMIT,
            AttemptCount,
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            processorFeeMinorUnits: null,
            networkReference: null,
            failureCode: null,
            failureDetail: null,
            nowUtc);

        _attempts.Add(attempt);
        Status = PaymentInstructionStatus.QUEUED;
        UpdatedAtUtc = nowUtc;
        return (key, attempt);
    }

    /// <summary>
    /// Golden Rule #2 ("Sent" is not "Paid"): HTTP 202 Accepted from ODFI only moves the
    /// instruction to ACCEPTED_BY_ODFI (never FINALIZED / CONFIRMED_PAID).
    /// </summary>
    public void MarkAchAcceptedByOdfi(
        PaymentRailAttempt attempt,
        string externalTransactionId,
        string? traceNumber,
        DateTimeOffset nowUtc)
    {
        if (Status is not (PaymentInstructionStatus.QUEUED or PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION))
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot mark ACH ACCEPTED_BY_ODFI from status '{Status}'.",
                httpStatusCode: 409);
        }

        attempt.UpdateOutcome(
            PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT,
            processorFeeMinorUnits: null,
            networkReference: traceNumber,
            failureCode: null,
            failureDetail: null);

        ExternalTransactionId = externalTransactionId;
        Status = PaymentInstructionStatus.ACCEPTED_BY_ODFI;
        LastDetail = "Accepted by ODFI for T+1/T+2 FedACH clearing window (not yet settled).";
        UpdatedAtUtc = nowUtc;
    }

    public void MarkAchSettledProvisional(string? externalTransactionId, DateTimeOffset nowUtc)
    {
        if (Status == PaymentInstructionStatus.FINALIZED)
        {
            return;
        }

        if (Status is not (PaymentInstructionStatus.ACCEPTED_BY_ODFI
            or PaymentInstructionStatus.QUEUED
            or PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION
            or PaymentInstructionStatus.SETTLED_PROVISIONAL))
        {
            throw new DomainException(
                "INVALID_INSTRUCTION_STATE",
                $"Cannot mark ACH SETTLED_PROVISIONAL from status '{Status}'.",
                httpStatusCode: 409);
        }

        if (!string.IsNullOrWhiteSpace(externalTransactionId))
        {
            ExternalTransactionId = externalTransactionId;
        }

        Status = PaymentInstructionStatus.SETTLED_PROVISIONAL;
        LastDetail = "ACH transfer settled provisionally (subject to corporate return window and BAI2 reconciliation).";
        UpdatedAtUtc = nowUtc;
    }

    public void MarkAchReturned(AchReturnReason reason, string? detail, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (reason.IsNoc)
        {
            throw new DomainException(
                "NOC_IS_NOT_A_RETURN",
                $"NOC code '{reason.Code}' does not return the ACH transfer.",
                httpStatusCode: 400);
        }

        var latest = _attempts.OrderByDescending(a => a.OccurredAtUtc).FirstOrDefault();
        latest?.UpdateOutcome(
            PaymentAttemptOutcome.RETURNED,
            processorFeeMinorUnits: null,
            networkReference: latest.NetworkReference,
            failureCode: reason.Code,
            failureDetail: detail ?? reason.Description);

        Status = PaymentInstructionStatus.RETURNED;
        ReturnOrDeclineCode = reason.Code;
        LastDetail = string.IsNullOrWhiteSpace(detail) ? $"{reason.Code}: {reason.Description}" : detail.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public void MarkAwaitingGatewayConfirmation(PaymentRailAttempt? attempt, string detail, DateTimeOffset nowUtc)
    {
        attempt?.UpdateOutcome(
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            processorFeeMinorUnits: null,
            networkReference: null,
            failureCode: "TIMEOUT",
            failureDetail: detail);

        Status = PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION;
        LastDetail = string.IsNullOrWhiteSpace(detail) ? "Gateway timed out; status inquiry scheduled." : detail.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public void MarkDeclined(
        PaymentRailAttempt? attempt,
        bool isHardDecline,
        string declineCode,
        string detail,
        DateTimeOffset nowUtc)
    {
        attempt?.UpdateOutcome(
            isHardDecline ? PaymentAttemptOutcome.DECLINED_HARD : PaymentAttemptOutcome.DECLINED_SOFT,
            processorFeeMinorUnits: null,
            networkReference: null,
            failureCode: declineCode,
            failureDetail: detail);

        Status = PaymentInstructionStatus.DECLINED;
        ReturnOrDeclineCode = declineCode.Trim();
        LastDetail = detail.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public void MarkDisputed(string disputeCode, long disputeFeeMinorUnits, string detail, DateTimeOffset nowUtc)
    {
        if (Status is not (PaymentInstructionStatus.CAPTURED or PaymentInstructionStatus.DISPUTED))
        {
            throw new DomainException(
                "DISPUTE_REQUIRES_CAPTURED",
                $"Chargeback dispute requires CAPTURED status; current status is '{Status}'.",
                httpStatusCode: 409);
        }

        if (disputeFeeMinorUnits < 0)
        {
            throw new DomainException("INVALID_DISPUTE_FEE", "Dispute fee cannot be negative.");
        }

        Status = PaymentInstructionStatus.DISPUTED;
        ReturnOrDeclineCode = string.IsNullOrWhiteSpace(disputeCode) ? "CHARGEBACK" : disputeCode.Trim();
        DisputeFeeMinorUnits = disputeFeeMinorUnits;
        LastDetail = string.IsNullOrWhiteSpace(detail) ? "Cardholder dispute / chargeback opened." : detail.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public void PrepareControlledRetry(string actorId, string actorRole, DateTimeOffset nowUtc)
    {
        if (actorRole is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Controlled retry requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        if (string.Equals(ReturnOrDeclineCode, "R29", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                "ACH_R29_REINITIATION_FORBIDDEN",
                "Cannot retry an R29 corporate unauthorized return without fresh debit-filter authorization.",
                httpStatusCode: 409);
        }

        if (Status is not (PaymentInstructionStatus.DECLINED
            or PaymentInstructionStatus.RETURNED
            or PaymentInstructionStatus.FAILED_UNCONFIRMED
            or PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION))
        {
            throw new DomainException(
                "RETRY_NOT_ALLOWED",
                $"Cannot prepare controlled retry from status '{Status}'.",
                httpStatusCode: 409);
        }

        if (Rail == PaymentRail.ACH_API && AttemptCount >= MaxAchR01Retries + 1)
        {
            throw new DomainException(
                "NACHA_RETRY_LIMIT_EXCEEDED",
                $"ACH instruction has reached the NACHA maximum of {MaxAchR01Retries} re-initiation attempts.",
                httpStatusCode: 409);
        }

        Status = PaymentInstructionStatus.CREATED;
        LastDetail = $"Controlled retry authorized by {actorId} for attempt #{AttemptCount + 1}.";
        UpdatedAtUtc = nowUtc;
    }

    private static void ValidateCommonCreateArgs(
        Guid tenantId,
        Guid instrumentId,
        Guid? renewalOrderId,
        Guid? invoiceId,
        Money amount)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        if (instrumentId == Guid.Empty)
        {
            throw new DomainException("INVALID_INSTRUMENT_ID", "Payment instrument ID is required.");
        }

        if (renewalOrderId is null && invoiceId is null)
        {
            throw new DomainException(
                "MISSING_PAYMENT_TARGET",
                "Payment instruction must reference either a RenewalOrderId or an InvoiceId.");
        }

        if (amount.AmountMinorUnits <= 0)
        {
            throw new DomainException("INVALID_PAYMENT_AMOUNT", "Payment instruction amount must be positive.");
        }
    }

    private static string? NormalizeInvoiceKind(Guid? invoiceId, string? invoiceKind)
    {
        if (invoiceId is null)
        {
            return null;
        }

        var normalized = string.IsNullOrWhiteSpace(invoiceKind)
            ? "RENEWAL"
            : invoiceKind.Trim().ToUpperInvariant();

        if (normalized is not ("SOFTWARE" or "RENEWAL"))
        {
            throw new DomainException("INVALID_INVOICE_KIND", "InvoiceKind must be SOFTWARE or RENEWAL.");
        }

        return normalized;
    }
}
