using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.RegisterPaymentInstrument;

public sealed record RegisterPaymentInstrumentCommand(
    string InstrumentType,
    string ExternalToken,
    string BrandOrBank,
    string Last4,
    string? RoutingNumber9Digits,
    int? ExpMonth,
    int? ExpYear,
    bool InstantVerified,
    bool IsDefault) : IRequest<PaymentInstrumentDto>;

public sealed class RegisterPaymentInstrumentCommandHandler(
    IRequestContext requestContext,
    ITenantPaymentInstrumentRepository instrumentRepository,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<RegisterPaymentInstrumentCommand, PaymentInstrumentDto>
{
    public async Task<PaymentInstrumentDto> Handle(RegisterPaymentInstrumentCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Registering a payment instrument requires COMPANY_ADMIN or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        if (!Enum.TryParse<PaymentInstrumentType>(request.InstrumentType?.Trim(), ignoreCase: true, out var instrumentType))
        {
            throw new DomainException(
                "INVALID_INSTRUMENT_TYPE",
                $"Invalid instrument type '{request.InstrumentType}'. Allowed: CARD, BANK_ACH.",
                httpStatusCode: 400);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        TenantPaymentInstrument instrument = instrumentType switch
        {
            PaymentInstrumentType.CARD => TenantPaymentInstrument.RegisterCard(
                tenantId,
                request.ExternalToken,
                request.BrandOrBank,
                request.Last4,
                request.ExpMonth ?? 0,
                request.ExpYear ?? 0,
                request.IsDefault,
                nowUtc),

            PaymentInstrumentType.BANK_ACH => TenantPaymentInstrument.RegisterBankAch(
                tenantId,
                request.ExternalToken,
                request.BrandOrBank,
                request.RoutingNumber9Digits ?? string.Empty,
                request.Last4,
                request.InstantVerified,
                request.IsDefault,
                nowUtc),

            _ => throw new DomainException("INVALID_INSTRUMENT_TYPE", "Unsupported payment instrument type.")
        };

        await instrumentRepository.AddAsync(instrument, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return instrument.ToDto();
    }
}
