using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Tenancy.Domain.Events;

public sealed record TenantOnboardedDomainEvent(
    Guid EventId,
    Guid TenantId,
    string LegalName,
    string BillingEmail,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public sealed record SoftwareInvoiceIssuedDomainEvent(
    Guid EventId,
    Guid TenantId,
    Guid InvoiceId,
    string InvoiceNumber,
    long TotalAmountMinorUnits,
    string Currency,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;
