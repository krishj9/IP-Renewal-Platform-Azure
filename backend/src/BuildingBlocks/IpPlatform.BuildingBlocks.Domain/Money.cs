namespace IpPlatform.BuildingBlocks.Domain;

/// <summary>
/// Immutable monetary value object backed exclusively by integer minor units (e.g., cents).
/// Never uses float or double.
/// </summary>
public sealed record Money
{
    public long AmountMinorUnits { get; }
    public string Currency { get; }

    private Money(long amountMinorUnits, string currency)
    {
        AmountMinorUnits = amountMinorUnits;
        Currency = currency;
    }

    public static Money FromMinorUnits(long amountMinorUnits, string currency)
    {
        if (amountMinorUnits < 0)
        {
            throw new DomainException("INVALID_MONEY_AMOUNT", "Monetary amount cannot be negative.");
        }

        var normalizedCurrency = NormalizeCurrency(currency);
        return new Money(amountMinorUnits, normalizedCurrency);
    }

    public static Money Usd(long cents) => FromMinorUnits(cents, "USD");

    public static Money Zero(string currency) => new(0, NormalizeCurrency(currency));

    public Money Multiply(int quantity)
    {
        if (quantity <= 0)
        {
            throw new DomainException("INVALID_QUANTITY", "Quantity must be greater than zero.");
        }

        return new Money(checked(AmountMinorUnits * quantity), Currency);
    }

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new Money(checked(left.AmountMinorUnits + right.AmountMinorUnits), left.Currency);
    }

    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        if (left.AmountMinorUnits < right.AmountMinorUnits)
        {
            throw new DomainException("NEGATIVE_MONEY_RESULT", "Subtraction result cannot be negative.");
        }

        return new Money(left.AmountMinorUnits - right.AmountMinorUnits, left.Currency);
    }

    private static string NormalizeCurrency(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new DomainException("INVALID_CURRENCY", "Currency code is required.");
        }

        var normalized = currency.Trim().ToUpperInvariant();
        if (normalized.Length != 3 || !normalized.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("INVALID_CURRENCY", $"Currency '{currency}' must be a 3-letter ISO 4217 code.");
        }

        return normalized;
    }

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (!string.Equals(left.Currency, right.Currency, StringComparison.Ordinal))
        {
            throw new DomainException(
                "CURRENCY_MISMATCH",
                $"Cannot combine amounts in different currencies: '{left.Currency}' and '{right.Currency}'.");
        }
    }

    public override string ToString() => $"{AmountMinorUnits} {Currency}";
}
