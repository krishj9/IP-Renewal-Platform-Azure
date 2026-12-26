using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.DecidePositivePayException;

public sealed record DecidePositivePayExceptionCommand(
    Guid PositivePayExceptionId,
    string Decision,
    string? Notes) : IRequest<PositivePayExceptionDto>;

public sealed class DecidePositivePayExceptionCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    IPositivePayExceptionRepository exceptionRepository,
    IBatchFileGenerator<PositivePayDecisionInstruction> decisionGenerator,
    IPgpCryptoService pgpCryptoService,
    IBankSftpTransport sftpTransport,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<DecidePositivePayExceptionCommand, PositivePayExceptionDto>
{
    public async Task<PositivePayExceptionDto> Handle(
        DecidePositivePayExceptionCommand request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (!Enum.TryParse<PositivePayDecision>(request.Decision?.Trim(), ignoreCase: true, out var decision))
        {
            throw new DomainException("INVALID_POSITIVE_PAY_DECISION", "Decision must be PAY or RETURN.", 400);
        }

        var ex = await exceptionRepository.GetByIdAsync(request.PositivePayExceptionId, tenantId, ct);
        if (ex is null)
        {
            throw new DomainException("POSITIVE_PAY_EXCEPTION_NOT_FOUND", "Positive Pay exception was not found for this tenant.", 404);
        }

        var nowUtc = timeProvider.GetUtcNow();
        if (decision == PositivePayDecision.PAY)
        {
            ex.DecidePay(requestContext.ActorId, requestContext.Role, request.Notes, nowUtc);
        }
        else
        {
            ex.DecideReturn(requestContext.ActorId, requestContext.Role, request.Notes, nowUtc);
        }

        var batchId = $"PPAY-DEC-{nowUtc:yyyyMMddHHmmss}-{ex.Id.ToString("N")[^4..].ToUpperInvariant()}";
        var generated = decisionGenerator.Generate(batchId, 'A', nowUtc, [
            new PositivePayDecisionInstruction(
                ex.BankItemReference,
                ex.InstrumentKind.ToString(),
                ex.PresentedSerialOrCompanyId,
                ex.PresentedAmount,
                decision.ToString(),
                requestContext.ActorId,
                ex.DecisionNotes ?? string.Empty)
        ]);
        var encrypted = await pgpCryptoService.EncryptAndSignAsync(
            generated.PlaintextFileName,
            generated.PlaintextUtf8Bytes,
            "bank-positive-pay-recipient",
            ct);

        await sftpTransport.UploadAtomicWithChecksumAsync("outbound/positive-pay/decisions", encrypted, ct);
        await unitOfWork.SaveChangesAsync(ct);

        if (ex.ExceptionTicketId.HasValue)
        {
            await exceptionTicketService.ResolveAsync(
                ex.ExceptionTicketId.Value,
                tenantId,
                $"POSITIVE_PAY_{decision}",
                ex.DecisionNotes,
                requestContext.ActorId,
                ct);
        }

        return ex.ToDto();
    }
}
