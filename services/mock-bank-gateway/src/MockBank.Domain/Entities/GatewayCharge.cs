namespace MockBank.Domain.Entities;

public sealed class GatewayCharge
{
    public Guid Id { get; private set; }
    public string ExternalChargeId { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public Guid TenantId { get; private set; }
    public Guid? PaymentInstructionId { get; private set; }
    public string Token { get; private set; } = string.Empty;
    public long AuthorizedAmountMinorUnits { get; private set; }
    public long CapturedAmountMinorUnits { get; private set; }
    public long RefundedAmountMinorUnits { get; private set; }
    public long ProcessorFeeMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string Status { get; private set; } = "AUTHORIZED"; // AUTHORIZED | CAPTURED | VOIDED | DECLINED | REFUNDED | PARTIALLY_REFUNDED
    public string? NetworkAuthCode { get; private set; }
    public string? DeclineCode { get; private set; }
    public string? DeclineDetail { get; private set; }
    public string? StatementDescriptor { get; private set; }
    public string? RemittanceReference { get; private set; }
    public string BehaviorApplied { get; private set; } = "SUCCESS";
    public bool ReportedInBai2 { get; private set; }
    public DateTimeOffset? AuthExpiresAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private GatewayCharge() { }

    public static GatewayCharge Authorize(
        string idempotencyKey,
        Guid tenantId,
        Guid? paymentInstructionId,
        string token,
        MinorUnitMoney amount,
        string statementDescriptor,
        string remittanceReference,
        MockBehaviorMode behavior,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new MockBankException("MISSING_IDEMPOTENCY_KEY", "Header 'Idempotency-Key' is required.");
        }

        BankingValidators.RejectRawPanSequence(token, nameof(token));
        BankingValidators.RejectRawPanSequence(statementDescriptor, nameof(statementDescriptor));
        MinorUnitMoney.Positive(amount.AmountMinorUnits, amount.Currency);

        var id = Guid.CreateVersion7();
        var extId = $"ch_mock_{id:N}"[..24];
        var authCode = $"{Math.Abs(StringComparer.Ordinal.GetHashCode(idempotencyKey)) % 900000 + 100000}";

        if (behavior == MockBehaviorMode.CARD_DECLINED)
        {
            return new GatewayCharge
            {
                Id = id,
                ExternalChargeId = extId,
                IdempotencyKey = idempotencyKey.Trim(),
                TenantId = tenantId,
                PaymentInstructionId = paymentInstructionId,
                Token = token.Trim(),
                AuthorizedAmountMinorUnits = amount.AmountMinorUnits,
                Currency = amount.Currency,
                Status = "DECLINED",
                DeclineCode = "card_declined",
                DeclineDetail = "Simulated card issuer decline (X-Mock-Behavior: CARD_DECLINED).",
                StatementDescriptor = statementDescriptor,
                RemittanceReference = remittanceReference,
                BehaviorApplied = behavior.ToString(),
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc
            };
        }

        return new GatewayCharge
        {
            Id = id,
            ExternalChargeId = extId,
            IdempotencyKey = idempotencyKey.Trim(),
            TenantId = tenantId,
            PaymentInstructionId = paymentInstructionId,
            Token = token.Trim(),
            AuthorizedAmountMinorUnits = amount.AmountMinorUnits,
            Currency = amount.Currency,
            Status = "AUTHORIZED",
            NetworkAuthCode = authCode,
            StatementDescriptor = statementDescriptor,
            RemittanceReference = remittanceReference,
            BehaviorApplied = behavior.ToString(),
            AuthExpiresAtUtc = nowUtc.AddDays(7),
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
    }

    public void EnsureIdempotentMatch(string token, long amountMinorUnits, string currency)
    {
        if (!string.Equals(Token, token.Trim(), StringComparison.Ordinal) ||
            AuthorizedAmountMinorUnits != amountMinorUnits ||
            !string.Equals(Currency, currency.Trim().ToUpperInvariant(), StringComparison.Ordinal))
        {
            throw new MockBankException(
                "IDEMPOTENCY_CONFLICT",
                $"Idempotency-Key '{IdempotencyKey}' was already used with a different token, amount, or currency.",
                httpStatusCode: 409);
        }
    }

    public void Capture(long? captureAmountMinorUnits, long feeVarianceMinorUnits, DateTimeOffset nowUtc)
    {
        if (Status == "CAPTURED")
        {
            return;
        }

        if (Status != "AUTHORIZED")
        {
            throw new MockBankException("INVALID_CHARGE_STATE", $"Cannot capture charge in state '{Status}'.", 409);
        }

        var amountToCapture = captureAmountMinorUnits ?? AuthorizedAmountMinorUnits;
        if (amountToCapture <= 0 || amountToCapture > AuthorizedAmountMinorUnits)
        {
            throw new MockBankException("INVALID_CAPTURE_AMOUNT", "Capture amount must be > 0 and <= authorized amount.");
        }

        // Integer minor-unit interchange fee (2.9% + $0.30 = 30 minor units) + optional FEE_VARIANCE delta.
        var baseFee = checked((amountToCapture * 290L / 10_000L) + 30L);
        ProcessorFeeMinorUnits = checked(baseFee + Math.Max(0L, feeVarianceMinorUnits));
        CapturedAmountMinorUnits = amountToCapture;
        Status = "CAPTURED";
        UpdatedAtUtc = nowUtc;
    }

    public void Void(DateTimeOffset nowUtc)
    {
        if (Status == "VOIDED")
        {
            return;
        }

        if (Status != "AUTHORIZED")
        {
            throw new MockBankException("INVALID_CHARGE_STATE", $"Cannot void charge in state '{Status}'.", 409);
        }

        Status = "VOIDED";
        UpdatedAtUtc = nowUtc;
    }

    public void Refund(long refundAmountMinorUnits, DateTimeOffset nowUtc)
    {
        if (Status is not ("CAPTURED" or "PARTIALLY_REFUNDED"))
        {
            throw new MockBankException("INVALID_CHARGE_STATE", $"Cannot refund charge in state '{Status}'.", 409);
        }

        var remaining = checked(CapturedAmountMinorUnits - RefundedAmountMinorUnits);
        if (refundAmountMinorUnits <= 0 || refundAmountMinorUnits > remaining)
        {
            throw new MockBankException("INVALID_REFUND_AMOUNT", $"Refund amount must be between 1 and {remaining} minor units.");
        }

        RefundedAmountMinorUnits = checked(RefundedAmountMinorUnits + refundAmountMinorUnits);
        Status = RefundedAmountMinorUnits == CapturedAmountMinorUnits ? "REFUNDED" : "PARTIALLY_REFUNDED";
        UpdatedAtUtc = nowUtc;
    }

    public void MarkReportedInBai2(DateTimeOffset nowUtc)
    {
        ReportedInBai2 = true;
        UpdatedAtUtc = nowUtc;
    }
}
