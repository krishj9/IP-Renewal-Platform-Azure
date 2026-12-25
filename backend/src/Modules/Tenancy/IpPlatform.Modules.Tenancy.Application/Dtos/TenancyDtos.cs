namespace IpPlatform.Modules.Tenancy.Application.Dtos;

public sealed record InvoiceLineItemDto(
    Guid LineItemId,
    string Category,
    string Description,
    int Quantity,
    long UnitAmountMinorUnits,
    long LineTotalMinorUnits,
    string Currency);

public sealed record InvoiceDto(
    Guid InvoiceId,
    Guid TenantId,
    Guid SubscriptionId,
    string InvoiceNumber,
    string InvoiceType,
    string Status,
    long TotalAmountMinorUnits,
    string Currency,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset DueAtUtc,
    IReadOnlyList<InvoiceLineItemDto> LineItems);

public sealed record OnboardTenantResultDto(
    Guid TenantId,
    string LegalName,
    string AdminFullName,
    string BillingEmail,
    string CountryCode,
    Guid SubscriptionId,
    string PlanTier,
    string SubscriptionStatus,
    long MonthlyAmountMinorUnits,
    string Currency,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    string PaymentMethodBrand,
    string PaymentMethodLast4,
    InvoiceDto InitialInvoice);
