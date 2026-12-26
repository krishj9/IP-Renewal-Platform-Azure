using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Docketing.Domain.ValueObjects;

public sealed record RuleVersion
{
    public const int MaxLength = 40;

    public string Value { get; }

    private RuleVersion()
    {
        Value = string.Empty;
    }

    private RuleVersion(string value)
    {
        Value = value;
    }

    public static RuleVersion Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException("INVALID_RULE_VERSION", "Rule version is required.", httpStatusCode: 400);
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length > MaxLength)
        {
            throw new DomainException(
                "INVALID_RULE_VERSION",
                $"Rule version cannot exceed {MaxLength} characters.",
                httpStatusCode: 400);
        }

        return new RuleVersion(normalized);
    }

    public override string ToString() => Value;
}
