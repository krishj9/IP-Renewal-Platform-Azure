using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

/// <summary>
/// Tokenized Credit Card (pm_cc_*) or Corporate ACH Bank (ba_tok_*) instrument belonging to a single tenant.
/// Never stores raw card numbers, CVV codes, or unmasked bank account numbers.
/// </summary>
public sealed class TenantPaymentInstrument : AggregateRoot<Guid>
{
    public const int MaxFailedVerifyAttempts = 3;
    public const long DefaultMicroDepositAMinorUnits = 32L;
    public const long DefaultMicroDepositBMinorUnits = 45L;

    public Guid TenantId { get; private set; }
    public PaymentInstrumentType InstrumentType { get; private set; }
    public string ExternalToken { get; private set; } = string.Empty;
    public string BrandOrBank { get; private set; } = string.Empty;
    public string Last4 { get; private set; } = string.Empty;
    public string? RoutingLast4 { get; private set; }
    public int? ExpMonth { get; private set; }
    public int? ExpYear { get; private set; }
    public InstrumentVerificationStatus VerificationStatus { get; private set; }
    public int FailedVerifyAttempts { get; private set; }
    public long? MicroDepositAMinorUnits { get; private set; }
    public long? MicroDepositBMinorUnits { get; private set; }
    public bool IsDefault { get; private set; }
    public string? StatusReason { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private TenantPaymentInstrument()
    {
    }

    private TenantPaymentInstrument(
        Guid id,
        Guid tenantId,
        PaymentInstrumentType instrumentType,
        string externalToken,
        string brandOrBank,
        string last4,
        string? routingLast4,
        int? expMonth,
        int? expYear,
        InstrumentVerificationStatus verificationStatus,
        long? microDepositAMinorUnits,
        long? microDepositBMinorUnits,
        bool isDefault,
        DateTimeOffset nowUtc) : base(id)
    {
        TenantId = tenantId;
        InstrumentType = instrumentType;
        ExternalToken = externalToken;
        BrandOrBank = brandOrBank;
        Last4 = last4;
        RoutingLast4 = routingLast4;
        ExpMonth = expMonth;
        ExpYear = expYear;
        VerificationStatus = verificationStatus;
        FailedVerifyAttempts = 0;
        MicroDepositAMinorUnits = microDepositAMinorUnits;
        MicroDepositBMinorUnits = microDepositBMinorUnits;
        IsDefault = isDefault;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public static TenantPaymentInstrument RegisterCard(
        Guid tenantId,
        string externalToken,
        string brand,
        string last4,
        int expMonth,
        int expYear,
        bool isDefault,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        PciSafetyGuard.EnsureNoRawCardSequence(externalToken, nameof(externalToken));
        PciSafetyGuard.EnsureNoRawCardSequence(brand, nameof(brand));
        PciSafetyGuard.EnsureNoRawCardSequence(last4, nameof(last4));

        var token = ValidateToken(externalToken, "pm_");
        var normalizedBrand = ValidateBrandOrBank(brand, "Card brand");
        var normalizedLast4 = ValidateLast4(last4);

        if (expMonth is < 1 or > 12)
        {
            throw new DomainException("INVALID_EXPIRY_MONTH", "Card expiry month must be between 1 and 12.");
        }

        if (expYear < nowUtc.Year || (expYear == nowUtc.Year && expMonth < nowUtc.Month))
        {
            throw new DomainException("EXPIRED_CARD", "Card expiration date is in the past.");
        }

        return new TenantPaymentInstrument(
            Guid.CreateVersion7(),
            tenantId,
            PaymentInstrumentType.CARD,
            token,
            normalizedBrand,
            normalizedLast4,
            routingLast4: null,
            expMonth,
            expYear,
            InstrumentVerificationStatus.VERIFIED,
            microDepositAMinorUnits: null,
            microDepositBMinorUnits: null,
            isDefault,
            nowUtc);
    }

    public static TenantPaymentInstrument RegisterBankAch(
        Guid tenantId,
        string externalToken,
        string bankName,
        string nineDigitRoutingNumber,
        string accountLast4,
        bool instantVerified,
        bool isDefault,
        DateTimeOffset nowUtc,
        long microDepositAMinorUnits = DefaultMicroDepositAMinorUnits,
        long microDepositBMinorUnits = DefaultMicroDepositBMinorUnits)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        PciSafetyGuard.EnsureNoRawCardSequence(externalToken, nameof(externalToken));
        PciSafetyGuard.EnsureNoRawCardSequence(bankName, nameof(bankName));

        var token = ValidateToken(externalToken, "ba_");
        var normalizedBank = ValidateBrandOrBank(bankName, "Bank name");
        var routingSummary = AbaRoutingSummary.FromFullRoutingNumber(nineDigitRoutingNumber);
        var normalizedLast4 = ValidateLast4(accountLast4);

        if (!instantVerified && (microDepositAMinorUnits is < 1 or > 99 || microDepositBMinorUnits is < 1 or > 99))
        {
            throw new DomainException(
                "INVALID_MICRO_DEPOSIT_AMOUNTS",
                "Micro-deposit verification amounts must each be between 1 and 99 minor units.");
        }

        return new TenantPaymentInstrument(
            Guid.CreateVersion7(),
            tenantId,
            PaymentInstrumentType.BANK_ACH,
            token,
            normalizedBank,
            normalizedLast4,
            routingSummary.RoutingLast4,
            expMonth: null,
            expYear: null,
            instantVerified
                ? InstrumentVerificationStatus.VERIFIED
                : InstrumentVerificationStatus.MICRO_DEPOSITS_SENT,
            instantVerified ? null : microDepositAMinorUnits,
            instantVerified ? null : microDepositBMinorUnits,
            isDefault,
            nowUtc);
    }

    /// <summary>
    /// Verifies the two sub-$1.00 micro-deposit credits in either order.
    /// Locks the instrument permanently after 3 failed attempts.
    /// Returns true if verified; false if mismatched (caller must still save FailedVerifyAttempts/lockout).
    /// </summary>
    public bool VerifyMicroDeposits(long amountAMinorUnits, long amountBMinorUnits, DateTimeOffset nowUtc)
    {
        if (InstrumentType != PaymentInstrumentType.BANK_ACH)
        {
            throw new DomainException(
                "NOT_A_BANK_INSTRUMENT",
                "Micro-deposit verification only applies to BANK_ACH payment instruments.",
                httpStatusCode: 409);
        }

        if (VerificationStatus == InstrumentVerificationStatus.VERIFIED)
        {
            return true;
        }

        if (VerificationStatus == InstrumentVerificationStatus.VERIFICATION_LOCKED)
        {
            throw new DomainException(
                "INSTRUMENT_VERIFICATION_LOCKED",
                "This bank account is permanently locked after 3 failed micro-deposit verification attempts.",
                httpStatusCode: 409);
        }

        if (VerificationStatus != InstrumentVerificationStatus.MICRO_DEPOSITS_SENT ||
            MicroDepositAMinorUnits is null ||
            MicroDepositBMinorUnits is null)
        {
            throw new DomainException(
                "MICRO_DEPOSITS_NOT_PENDING",
                $"Bank instrument in status '{VerificationStatus}' cannot be verified via micro-deposits.",
                httpStatusCode: 409);
        }

        var expectedA = MicroDepositAMinorUnits.Value;
        var expectedB = MicroDepositBMinorUnits.Value;

        var matched =
            (amountAMinorUnits == expectedA && amountBMinorUnits == expectedB) ||
            (amountAMinorUnits == expectedB && amountBMinorUnits == expectedA);

        UpdatedAtUtc = nowUtc;

        if (matched)
        {
            VerificationStatus = InstrumentVerificationStatus.VERIFIED;
            StatusReason = "Micro-deposits verified.";
            return true;
        }

        FailedVerifyAttempts++;
        if (FailedVerifyAttempts >= MaxFailedVerifyAttempts)
        {
            VerificationStatus = InstrumentVerificationStatus.VERIFICATION_LOCKED;
            StatusReason = "Locked after 3 failed micro-deposit verification attempts.";
        }
        else
        {
            StatusReason = $"Micro-deposit mismatch (attempt {FailedVerifyAttempts} of {MaxFailedVerifyAttempts}).";
        }

        return false;
    }

    public void EnsureUsableForPayment(PaymentRail targetRail)
    {
        if (targetRail == PaymentRail.CREDIT_CARD_API && InstrumentType != PaymentInstrumentType.CARD)
        {
            throw new DomainException(
                "INSTRUMENT_RAIL_MISMATCH",
                "Credit Card API rail requires a CARD payment instrument.",
                httpStatusCode: 400);
        }

        if (targetRail == PaymentRail.ACH_API && InstrumentType != PaymentInstrumentType.BANK_ACH)
        {
            throw new DomainException(
                "INSTRUMENT_RAIL_MISMATCH",
                "ACH API rail requires a BANK_ACH payment instrument.",
                httpStatusCode: 400);
        }

        if (VerificationStatus != InstrumentVerificationStatus.VERIFIED)
        {
            throw new DomainException(
                "INSTRUMENT_NOT_VERIFIED",
                $"Payment instrument is in status '{VerificationStatus}' and cannot be used until VERIFIED.",
                httpStatusCode: 409);
        }
    }

    public void MarkDebitFilterBlocked(string reason, DateTimeOffset nowUtc)
    {
        VerificationStatus = InstrumentVerificationStatus.DEBIT_FILTER_BLOCKED;
        StatusReason = string.IsNullOrWhiteSpace(reason)
            ? "Blocked by corporate ACH Debit Filter (R29). Tenant must allowlist Company ID before re-authorization."
            : reason.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public void Invalidate(string reason, DateTimeOffset nowUtc)
    {
        VerificationStatus = InstrumentVerificationStatus.INVALIDATED;
        StatusReason = string.IsNullOrWhiteSpace(reason) ? "Instrument invalidated by network response." : reason.Trim();
        IsDefault = false;
        UpdatedAtUtc = nowUtc;
    }

    public void FlagNocUpdateRequired(string nocCode, string detail, DateTimeOffset nowUtc)
    {
        // Per NACHA rules, NOC does not fail the current transaction; keep VERIFIED while flagging update requirement.
        StatusReason = $"NOC {nocCode}: {detail}".Trim();
        UpdatedAtUtc = nowUtc;
    }

    private static string ValidateToken(string raw, string requiredPrefix)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new DomainException("INVALID_PAYMENT_TOKEN", "Vault payment token is required.");
        }

        var trimmed = raw.Trim();
        if (trimmed.Length is < 8 or > 128 || !trimmed.StartsWith(requiredPrefix, StringComparison.Ordinal))
        {
            throw new DomainException(
                "INVALID_PAYMENT_TOKEN",
                $"Payment token must be a tokenized vault reference starting with '{requiredPrefix}' (8-128 chars).");
        }

        return trimmed;
    }

    private static string ValidateBrandOrBank(string raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length > 80)
        {
            throw new DomainException("INVALID_INSTRUMENT_LABEL", $"{label} is required (max 80 chars).");
        }

        return raw.Trim();
    }

    private static string ValidateLast4(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length != 4 || !raw.Trim().All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_LAST4", "Last4 must be exactly 4 numeric digits.");
        }

        return raw.Trim();
    }
}
