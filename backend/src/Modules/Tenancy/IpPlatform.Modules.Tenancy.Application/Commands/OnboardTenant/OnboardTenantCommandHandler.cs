using FluentValidation;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using IpPlatform.Modules.Tenancy.Application.IntegrationEvents;
using IpPlatform.Modules.Tenancy.Application.Ports;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Tenancy.Application.Commands.OnboardTenant;

public sealed class OnboardTenantCommandHandler(
    IRequestContext requestContext,
    ITenantRepository tenantRepository,
    ISubscriptionRepository subscriptionRepository,
    ISoftwareInvoiceRepository invoiceRepository,
    ITenancyUnitOfWork unitOfWork,
    IValidator<OnboardTenantCommand> validator)
    : IRequestHandler<OnboardTenantCommand, OnboardTenantResultDto>
{
    public async Task<OnboardTenantResultDto> Handle(
        OnboardTenantCommand command,
        CancellationToken ct)
    {
        if (!string.Equals(requestContext.Role, Roles.System, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Onboarding a new tenant requires role '{Roles.System}'.",
                httpStatusCode: 403);
        }

        var validation = await validator.ValidateAsync(command, ct);
        if (!validation.IsValid)
        {
            var message = string.Join(" ", validation.Errors.Select(e => e.ErrorMessage));
            throw new DomainException("VALIDATION_FAILED", message, httpStatusCode: 400);
        }

        var normalizedLegalName = command.LegalName.Trim();
        if (await tenantRepository.ExistsByLegalNameAsync(normalizedLegalName, ct))
        {
            throw new DomainException(
                "TENANT_ALREADY_EXISTS",
                $"A tenant with legal name '{normalizedLegalName}' already exists.",
                httpStatusCode: 409);
        }

        var nowUtc = DateTimeOffset.UtcNow;

        var tenant = Tenant.Onboard(
            normalizedLegalName,
            command.AdminFullName,
            command.BillingEmail,
            command.CountryCode,
            nowUtc);

        var paymentMethod = PaymentMethodSummary.Create(
            command.PaymentMethodBrand,
            command.PaymentMethodLast4,
            command.PaymentMethodToken);

        var subscription = Subscription.ActivateStandardPlan(
            tenant.Id,
            paymentMethod,
            nowUtc);

        var invoice = SoftwareInvoice.IssueForSubscription(
            subscription,
            nowUtc);

        await tenantRepository.AddAsync(tenant, ct);
        await subscriptionRepository.AddAsync(subscription, ct);
        await invoiceRepository.AddAsync(invoice, ct);

        await unitOfWork.EnqueueAsync(new TenantOnboardedIntegrationEvent(
            Guid.CreateVersion7(),
            tenant.Id,
            tenant.LegalName,
            tenant.BillingEmail,
            subscription.Id,
            subscription.PlanTier.ToString(),
            invoice.Id,
            invoice.InvoiceNumber,
            subscription.MonthlyFee.AmountMinorUnits,
            subscription.MonthlyFee.Currency,
            nowUtc), ct);

        // Single atomic transaction: Tenant + Subscription + SoftwareInvoice + OutboxMessage + ops.audit_entries
        await unitOfWork.SaveChangesAsync(ct);

        var invoiceDto = new InvoiceDto(
            invoice.Id,
            invoice.TenantId,
            invoice.SubscriptionId,
            invoice.InvoiceNumber,
            invoice.InvoiceType.ToString(),
            invoice.Status.ToString(),
            invoice.TotalAmount.AmountMinorUnits,
            invoice.TotalAmount.Currency,
            invoice.IssuedAtUtc,
            invoice.DueAtUtc,
            invoice.LineItems.Select(li => new InvoiceLineItemDto(
                li.Id,
                li.Category.ToString(),
                li.Description,
                li.Quantity,
                li.UnitAmount.AmountMinorUnits,
                li.LineTotal.AmountMinorUnits,
                li.UnitAmount.Currency)).ToList());

        return new OnboardTenantResultDto(
            tenant.Id,
            tenant.LegalName,
            tenant.AdminFullName,
            tenant.BillingEmail,
            tenant.CountryCode,
            subscription.Id,
            subscription.PlanTier.ToString(),
            subscription.Status.ToString(),
            subscription.MonthlyFee.AmountMinorUnits,
            subscription.MonthlyFee.Currency,
            subscription.BillingCycle.PeriodStart,
            subscription.BillingCycle.PeriodEnd,
            subscription.PaymentMethod.Brand,
            subscription.PaymentMethod.Last4,
            invoiceDto);
    }
}
