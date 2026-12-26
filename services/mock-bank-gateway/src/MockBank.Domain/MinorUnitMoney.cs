using System.Text.RegularExpressions;

namespace MockBank.Domain;

public readonly record struct MinorUnitMoney
{
    public long AmountMinorUnits { get; }
    public string Currency { get; }

    private MinorUnitMoney(long amountMinorUnits, string currency)
    {
        AmountMinorUnits = amountMinorUnits;
        Currency = currency;
    }

    public static MinorUnitMoney FromMinorUnits(long amountMinorUnits, string currency = "USD")
    {
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3)
        {
            throw new MockBankException("INVALID_CURRENCY", "Currency must be a 3-letter ISO code.");
        }

        return new MinorUnitMoney(amountMinorUnits, currency.Trim().ToUpperInvariant());
    }

    public static MinorUnitMoney Positive(long amountMinorUnits, string currency = "USD")
    {
        if (amountMinorUnits <= 0)
        {
            throw new MockBankException("INVALID_AMOUNT", "AmountMinorUnits must be greater than zero.");
        }

        return FromMinorUnits(amountMinorUnits, currency);
    }

    public MinorUnitMoney Add(MinorUnitMoney other)
    {
        EnsureSameCurrency(other);
        return new MinorUnitMoney(checked(AmountMinorUnits + other.AmountMinorUnits), Currency);
    }

    public MinorUnitMoney Subtract(MinorUnitMoney other)
    {
        EnsureSameCurrency(other);
        return new MinorUnitMoney(checked(AmountMinorUnits - other.AmountMinorUnits), Currency);
    }

    private void EnsureSameCurrency(MinorUnitMoney other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            throw new MockBankException(
                "CURRENCY_MISMATCH",
                $"Cannot combine '{Currency}' with '{other.Currency}'.");
        }
    }
}

public enum MockBehaviorMode
{
    SUCCESS = 0,
    TIMEOUT = 1,
    CARD_DECLINED = 2,
    ACH_R01_NSF = 3,
    PARTIAL_BATCH_FAIL = 4,
    FEE_VARIANCE = 5
}

public static partial class BankingValidators
{
    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){13,19}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex RawPanRegex();

    public static void RejectRawPanSequence(string? value, string fieldName)
    {
        if (!string.IsNullOrWhiteSpace(value) && RawPanRegex().IsMatch(value))
        {
            throw new MockBankException(
                "PCI_RAW_PAN_REJECTED",
                $"Field '{fieldName}' must never contain a raw 13-19 digit PAN.",
                httpStatusCode: 400);
        }
    }

    public static string ValidateAbaRouting9Digits(string routingNumber)
    {
        var trimmed = routingNumber?.Trim() ?? string.Empty;
        if (trimmed.Length != 9 || !trimmed.All(char.IsAsciiDigit))
        {
            throw new MockBankException("INVALID_ABA_ROUTING", "ABA routing number must be exactly 9 numeric digits.");
        }

        var d = trimmed.Select(c => c - '0').ToArray();
        var checksum = (3 * (d[0] + d[3] + d[6]) + 7 * (d[1] + d[4] + d[7]) + (d[2] + d[5] + d[8])) % 10;
        if (checksum != 0)
        {
            throw new MockBankException("INVALID_ABA_CHECKSUM", $"ABA routing number '{trimmed}' failed mod-10 checksum.");
        }

        return trimmed;
    }

    public static string ValidateB2bSecCode(string? secCode)
    {
        var normalized = secCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized is "PPD" or "WEB")
        {
            throw new MockBankException(
                "CONSUMER_SEC_CODE_FORBIDDEN",
                $"Consumer SEC code '{normalized}' is forbidden. Use B2B 'CCD' or 'CTX'.");
        }

        if (normalized is not ("CCD" or "CTX"))
        {
            throw new MockBankException(
                "INVALID_SEC_CODE",
                $"SEC code '{secCode}' is not supported. Allowed B2B values: CCD, CTX.");
        }

        return normalized;
    }

    public static string ValidateLast4(string? last4)
    {
        var trimmed = last4?.Trim() ?? string.Empty;
        if (trimmed.Length != 4 || !trimmed.All(char.IsAsciiDigit))
        {
            throw new MockBankException("INVALID_LAST4", "Last4 must be exactly 4 numeric digits.");
        }

        return trimmed;
    }

    public static MockBehaviorMode ParseBehaviorOrDefault(string? raw, MockBehaviorMode fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (!Enum.TryParse<MockBehaviorMode>(raw.Trim(), ignoreCase: true, out var parsed))
        {
            throw new MockBankException(
                "INVALID_MOCK_BEHAVIOR",
                $"Unknown X-Mock-Behavior '{raw}'. Allowed: {string.Join(", ", Enum.GetNames<MockBehaviorMode>())}.");
        }

        return parsed;
    }
}
