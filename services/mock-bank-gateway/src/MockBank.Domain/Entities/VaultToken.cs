namespace MockBank.Domain.Entities;

public sealed class VaultToken
{
    public const int MaxVerifyAttempts = 3;
    public const int DefaultMicroDepositA = 32;
    public const int DefaultMicroDepositB = 45;

    public Guid Id { get; private set; }
    public string Token { get; private set; } = string.Empty;
    public string InstrumentType { get; private set; } = string.Empty; // CARD | BANK_ACH
    public string BrandOrBank { get; private set; } = string.Empty;
    public string Last4 { get; private set; } = string.Empty;
    public string? RoutingLast4 { get; private set; }
    public int? ExpMonth { get; private set; }
    public int? ExpYear { get; private set; }
    public string VerificationStatus { get; private set; } = "UNVERIFIED"; // UNVERIFIED | MICRO_DEPOSITS_SENT | VERIFIED | LOCKED
    public int MicroDepositAmountA { get; private set; }
    public int MicroDepositAmountB { get; private set; }
    public int FailedVerifyAttempts { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private VaultToken() { }

    public static VaultToken CreateCard(
        string brand,
        string last4,
        int expMonth,
        int expYear,
        DateTimeOffset nowUtc)
    {
        BankingValidators.RejectRawPanSequence(brand, nameof(brand));
        var cleanLast4 = BankingValidators.ValidateLast4(last4);
        if (expMonth is < 1 or > 12)
        {
            throw new MockBankException("INVALID_EXP_MONTH", "ExpMonth must be between 1 and 12.");
        }

        if (expYear < nowUtc.Year || expYear > nowUtc.Year + 25)
        {
            throw new MockBankException("INVALID_EXP_YEAR", "ExpYear is out of valid range.");
        }

        return new VaultToken
        {
            Id = Guid.CreateVersion7(),
            Token = $"pm_cc_{Guid.CreateVersion7():N}"[..24],
            InstrumentType = "CARD",
            BrandOrBank = string.IsNullOrWhiteSpace(brand) ? "VISA" : brand.Trim().ToUpperInvariant(),
            Last4 = cleanLast4,
            ExpMonth = expMonth,
            ExpYear = expYear,
            VerificationStatus = "VERIFIED",
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
    }

    public static VaultToken CreateBankAch(
        string bankName,
        string last4,
        string routingNumber9Digits,
        bool instantVerified,
        DateTimeOffset nowUtc)
    {
        BankingValidators.RejectRawPanSequence(bankName, nameof(bankName));
        var cleanLast4 = BankingValidators.ValidateLast4(last4);
        var cleanRouting = BankingValidators.ValidateAbaRouting9Digits(routingNumber9Digits);

        return new VaultToken
        {
            Id = Guid.CreateVersion7(),
            Token = $"ba_tok_{Guid.CreateVersion7():N}"[..24],
            InstrumentType = "BANK_ACH",
            BrandOrBank = string.IsNullOrWhiteSpace(bankName) ? "Mock Commercial Bank" : bankName.Trim(),
            Last4 = cleanLast4,
            RoutingLast4 = cleanRouting[^4..],
            VerificationStatus = instantVerified ? "VERIFIED" : "MICRO_DEPOSITS_SENT",
            MicroDepositAmountA = instantVerified ? 0 : DefaultMicroDepositA,
            MicroDepositAmountB = instantVerified ? 0 : DefaultMicroDepositB,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
    }

    public bool VerifyMicroDeposits(int amountA, int amountB, DateTimeOffset nowUtc)
    {
        if (InstrumentType != "BANK_ACH")
        {
            throw new MockBankException("NOT_BANK_ACH", "Micro-deposit verification applies only to BANK_ACH tokens.");
        }

        if (VerificationStatus == "VERIFIED")
        {
            return true;
        }

        if (VerificationStatus == "LOCKED")
        {
            throw new MockBankException("VERIFICATION_LOCKED", "Token is permanently locked after 3 failed attempts.", 409);
        }

        var matched = (amountA == MicroDepositAmountA && amountB == MicroDepositAmountB) ||
                      (amountA == MicroDepositAmountB && amountB == MicroDepositAmountA);

        if (matched)
        {
            VerificationStatus = "VERIFIED";
            UpdatedAtUtc = nowUtc;
            return true;
        }

        FailedVerifyAttempts++;
        if (FailedVerifyAttempts >= MaxVerifyAttempts)
        {
            VerificationStatus = "LOCKED";
        }

        UpdatedAtUtc = nowUtc;
        return false;
    }
}
