using FluentValidation;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using MediatR;

namespace IpPlatform.Modules.Tenancy.Application.Commands.OnboardTenant;

public sealed record OnboardTenantCommand(
    string LegalName,
    string AdminFullName,
    string BillingEmail,
    string CountryCode,
    string PaymentMethodBrand,
    string PaymentMethodLast4,
    string PaymentMethodToken) : IRequest<OnboardTenantResultDto>;

public sealed class OnboardTenantCommandValidator : AbstractValidator<OnboardTenantCommand>
{
    public OnboardTenantCommandValidator()
    {
        RuleFor(x => x.LegalName)
            .NotEmpty().WithMessage("Legal name is required.")
            .MaximumLength(200);

        RuleFor(x => x.AdminFullName)
            .NotEmpty().WithMessage("Admin full name is required.")
            .MaximumLength(150);

        RuleFor(x => x.BillingEmail)
            .NotEmpty().WithMessage("Billing email is required.")
            .EmailAddress().WithMessage("Billing email must be valid.")
            .MaximumLength(254);

        RuleFor(x => x.CountryCode)
            .NotEmpty().WithMessage("Country code is required.")
            .Length(2).WithMessage("Country code must be 2 letters (ISO 3166-1 alpha-2).")
            .Matches("^[A-Za-z]{2}$").WithMessage("Country code must contain only ASCII letters.");

        RuleFor(x => x.PaymentMethodBrand)
            .NotEmpty().WithMessage("Payment method brand is required.")
            .MaximumLength(32);

        RuleFor(x => x.PaymentMethodLast4)
            .NotEmpty().WithMessage("Payment method last 4 digits are required.")
            .Matches("^[0-9]{4}$").WithMessage("Payment method last4 must be exactly 4 digits.");

        RuleFor(x => x.PaymentMethodToken)
            .NotEmpty().WithMessage("Mock payment method token is required.")
            .MaximumLength(128);
    }
}
