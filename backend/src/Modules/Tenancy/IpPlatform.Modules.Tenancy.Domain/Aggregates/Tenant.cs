using System.Net.Mail;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using IpPlatform.Modules.Tenancy.Domain.Events;

namespace IpPlatform.Modules.Tenancy.Domain.Aggregates;

public sealed class Tenant : AggregateRoot<Guid>
{
    public string LegalName { get; private set; } = string.Empty;
    public string AdminFullName { get; private set; } = string.Empty;
    public string BillingEmail { get; private set; } = string.Empty;
    public string CountryCode { get; private set; } = string.Empty;
    public TenantStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }

    private Tenant()
    {
    }

    private Tenant(
        Guid id,
        string legalName,
        string adminFullName,
        string billingEmail,
        string countryCode,
        DateTimeOffset createdAtUtc) : base(id)
    {
        LegalName = legalName;
        AdminFullName = adminFullName;
        BillingEmail = billingEmail;
        CountryCode = countryCode;
        Status = TenantStatus.ACTIVE;
        CreatedAtUtc = createdAtUtc;
    }

    public static Tenant Onboard(
        string legalName,
        string adminFullName,
        string billingEmail,
        string countryCode,
        DateTimeOffset nowUtc)
    {
        var normalizedName = legalName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new DomainException("INVALID_LEGAL_NAME", "Tenant legal name is required.");
        }

        var normalizedAdmin = adminFullName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedAdmin))
        {
            throw new DomainException("INVALID_ADMIN_NAME", "Admin full name is required.");
        }

        var normalizedEmail = billingEmail?.Trim() ?? string.Empty;
        if (!MailAddress.TryCreate(normalizedEmail, out var parsedEmail) ||
            !string.Equals(parsedEmail.Address, normalizedEmail, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException("INVALID_BILLING_EMAIL", "A valid billing email address is required.");
        }

        var normalizedCountry = countryCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedCountry.Length != 2 || !normalizedCountry.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("INVALID_COUNTRY_CODE", "Country code must be a 2-letter ISO 3166-1 alpha-2 code.");
        }

        var tenant = new Tenant(
            Guid.CreateVersion7(),
            normalizedName,
            normalizedAdmin,
            normalizedEmail.ToLowerInvariant(),
            normalizedCountry,
            nowUtc);

        tenant.RaiseDomainEvent(new TenantOnboardedDomainEvent(
            Guid.CreateVersion7(),
            tenant.Id,
            tenant.LegalName,
            tenant.BillingEmail,
            nowUtc));

        return tenant;
    }
}
