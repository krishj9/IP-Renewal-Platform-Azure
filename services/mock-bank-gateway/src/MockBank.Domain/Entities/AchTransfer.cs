namespace MockBank.Domain.Entities;

public sealed class AchTransfer
{
    public Guid Id { get; private set; }
    public string ExternalTransferId { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public Guid TenantId { get; private set; }
    public Guid? PaymentInstructionId { get; private set; }
    public string BankAccountToken { get; private set; } = string.Empty;
    public string Direction { get; private set; } = "DEBIT"; // DEBIT | CREDIT
    public string SecCode { get; private set; } = "CCD"; // CCD | CTX
    public long AmountMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string TraceNumber { get; private set; } = string.Empty;
    public string Status { get; private set; } = "ACCEPTED_BY_ODFI"; // ACCEPTED_BY_ODFI | SETTLED | RETURNED
    public string? ReturnCode { get; private set; }
    public string? ReturnDetail { get; private set; }
    public string? RemittanceReference { get; private set; }
    public string BehaviorApplied { get; private set; } = "SUCCESS";
    public DateTimeOffset EffectiveSettlementAtUtc { get; private set; }
    public bool ReportedInBai2 { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private AchTransfer() { }

    public static AchTransfer Submit(
        string idempotencyKey,
        Guid tenantId,
        Guid? paymentInstructionId,
        string bankAccountToken,
        string direction,
        string secCode,
        MinorUnitMoney amount,
        string remittanceReference,
        MockBehaviorMode behavior,
        DateTimeOffset nowUtc,
        int settlementDelaySeconds = 15)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new MockBankException("MISSING_IDEMPOTENCY_KEY", "Header 'Idempotency-Key' is required.");
        }

        BankingValidators.RejectRawPanSequence(bankAccountToken, nameof(bankAccountToken));
        var validSec = BankingValidators.ValidateB2bSecCode(secCode);
        MinorUnitMoney.Positive(amount.AmountMinorUnits, amount.Currency);

        var dir = direction.Trim().ToUpperInvariant();
        if (dir is not ("DEBIT" or "CREDIT" or "INBOUND_COLLECTION" or "OUTBOUND_DISBURSEMENT"))
        {
            throw new MockBankException("INVALID_ACH_DIRECTION", $"Unsupported ACH direction '{direction}'.");
        }

        var canonicalDir = dir is "CREDIT" or "OUTBOUND_DISBURSEMENT" ? "CREDIT" : "DEBIT";
        var id = Guid.CreateVersion7();
        var seq = Math.Abs(StringComparer.Ordinal.GetHashCode(idempotencyKey)) % 9_000_000 + 1_000_000;
        var trace = $"02100002{seq:D7}";

        return new AchTransfer
        {
            Id = id,
            ExternalTransferId = $"ach_mock_{id:N}"[..24],
            IdempotencyKey = idempotencyKey.Trim(),
            TenantId = tenantId,
            PaymentInstructionId = paymentInstructionId,
            BankAccountToken = bankAccountToken.Trim(),
            Direction = canonicalDir,
            SecCode = validSec,
            AmountMinorUnits = amount.AmountMinorUnits,
            Currency = amount.Currency,
            TraceNumber = trace,
            Status = "ACCEPTED_BY_ODFI",
            RemittanceReference = remittanceReference,
            BehaviorApplied = behavior.ToString(),
            EffectiveSettlementAtUtc = nowUtc.AddSeconds(Math.Max(1, settlementDelaySeconds)),
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
    }

    public void EnsureIdempotentMatch(string bankAccountToken, long amountMinorUnits, string secCode)
    {
        if (!string.Equals(BankAccountToken, bankAccountToken.Trim(), StringComparison.Ordinal) ||
            AmountMinorUnits != amountMinorUnits ||
            !string.Equals(SecCode, secCode.Trim().ToUpperInvariant(), StringComparison.Ordinal))
        {
            throw new MockBankException(
                "IDEMPOTENCY_CONFLICT",
                $"Idempotency-Key '{IdempotencyKey}' was already used with different ACH parameters.",
                httpStatusCode: 409);
        }
    }

    public void MarkSettled(DateTimeOffset nowUtc)
    {
        if (Status == "SETTLED")
        {
            return;
        }

        if (Status == "RETURNED")
        {
            throw new MockBankException("INVALID_ACH_STATE", "Cannot settle an already returned ACH transfer.", 409);
        }

        Status = "SETTLED";
        UpdatedAtUtc = nowUtc;
    }

    public void MarkReturned(string returnCode, string detail, DateTimeOffset nowUtc)
    {
        var code = returnCode.Trim().ToUpperInvariant();
        if (code is not ("R01" or "R02" or "R03" or "R04" or "R10" or "R29"))
        {
            throw new MockBankException("INVALID_ACH_RETURN_CODE", $"Unsupported ACH return code '{returnCode}'.");
        }

        Status = "RETURNED";
        ReturnCode = code;
        ReturnDetail = detail;
        UpdatedAtUtc = nowUtc;
    }

    public void MarkReportedInBai2(DateTimeOffset nowUtc)
    {
        ReportedInBai2 = true;
        UpdatedAtUtc = nowUtc;
    }
}
