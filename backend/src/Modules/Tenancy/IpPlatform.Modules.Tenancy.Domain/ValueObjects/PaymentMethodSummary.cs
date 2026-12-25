using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Tenancy.Domain.ValueObjects;

public sealed record PaymentMethodSummary
{
    public string Brand { get; }
    public string Last4 { get; }
    public string ExternalToken { get; }

    private PaymentMethodSummary(string brand, string last4, string externalToken)
    {
        Brand = brand;
        Last4 = last4;
        ExternalToken = externalToken;
    }

    public static PaymentMethodSummary Create(string brand, string last4, string externalToken)
    {
        if (string.IsNullOrWhiteSpace(brand))
        {
            throw new DomainException("INVALID_PAYMENT_METHOD", "Payment method brand is required.");
        }

        var normalizedLast4 = last4?.Trim() ?? string.Empty;
        if (normalizedLast4.Length != 4 || !normalizedLast4.All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_PAYMENT_METHOD_LAST4", "Payment method last4 must be exactly 4 digits.");
        }

        if (string.IsNullOrWhiteSpace(externalToken))
        {
            throw new DomainException("INVALID_PAYMENT_METHOD_TOKEN", "Payment method token is required.");
        }

        return new PaymentMethodSummary(
            brand.Trim().ToUpperInvariant(),
            normalizedLast4,
            externalToken.Trim());
    }
}
