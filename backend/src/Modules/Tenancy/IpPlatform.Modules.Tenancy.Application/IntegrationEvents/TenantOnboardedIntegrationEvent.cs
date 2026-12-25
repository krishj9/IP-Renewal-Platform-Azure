using IpPlatform.BuildingBlocks.Application.Abstractions;

namespace IpPlatform.Modules.Tenancy.Application.IntegrationEvents;

public sealed record TenantOnboardedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    string LegalName,
    string BillingEmail,
    Guid SubscriptionId,
    string PlanTier,
    Guid InitialInvoiceId,
    string InitialInvoiceNumber,
    long MonthlyAmountMinorUnits,
    string Currency,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;
