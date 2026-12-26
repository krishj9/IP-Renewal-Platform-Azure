using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Docketing.Domain.ValueObjects;

public sealed record JurisdictionCode
{
    public string Value { get; }

    private JurisdictionCode()
    {
        Value = string.Empty;
    }

    private JurisdictionCode(string value)
    {
        Value = value;
    }

    public static JurisdictionCode Create(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new DomainException("INVALID_JURISDICTION", "Jurisdiction code is required.", httpStatusCode: 400);
        }

        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != 2 || !char.IsAsciiLetterUpper(normalized[0]) || !char.IsAsciiLetterUpper(normalized[1]))
        {
            throw new DomainException(
                "INVALID_JURISDICTION",
                $"Jurisdiction code '{code}' must be a 2-letter uppercase code (e.g., US, EP, JP).",
                httpStatusCode: 400);
        }

        return new JurisdictionCode(normalized);
    }

    public override string ToString() => Value;
}
