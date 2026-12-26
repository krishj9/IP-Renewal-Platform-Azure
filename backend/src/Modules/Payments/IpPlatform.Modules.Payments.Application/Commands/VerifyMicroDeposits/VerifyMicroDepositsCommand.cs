using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.VerifyMicroDeposits;

public sealed record VerifyMicroDepositsCommand(
    Guid InstrumentId,
    long AmountAMinorUnits,
    long AmountBMinorUnits) : IRequest<VerifyMicroDepositsResultDto>;

public sealed class VerifyMicroDepositsCommandHandler(
    IRequestContext requestContext,
    ITenantPaymentInstrumentRepository instrumentRepository,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<VerifyMicroDepositsCommand, VerifyMicroDepositsResultDto>
{
    public async Task<VerifyMicroDepositsResultDto> Handle(VerifyMicroDepositsCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Verifying micro-deposits requires COMPANY_ADMIN or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        var instrument = await instrumentRepository.GetByIdAsync(request.InstrumentId, tenantId, ct);
        if (instrument is null)
        {
            throw new DomainException(
                "PAYMENT_INSTRUMENT_NOT_FOUND",
                "Payment instrument was not found for this tenant.",
                httpStatusCode: 404);
        }

        var verified = instrument.VerifyMicroDeposits(
            request.AmountAMinorUnits,
            request.AmountBMinorUnits,
            DateTimeOffset.UtcNow);

        // Always commit so FailedVerifyAttempts and 3-strike VERIFICATION_LOCKED persist + audit!
        await unitOfWork.SaveChangesAsync(ct);

        return new VerifyMicroDepositsResultDto(
            instrument.Id,
            verified,
            instrument.VerificationStatus.ToString(),
            instrument.FailedVerifyAttempts,
            instrument.StatusReason);
    }
}
