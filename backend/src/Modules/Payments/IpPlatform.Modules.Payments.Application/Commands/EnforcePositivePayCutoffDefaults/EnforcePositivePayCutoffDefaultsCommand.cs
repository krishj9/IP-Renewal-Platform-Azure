using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.EnforcePositivePayCutoffDefaults;

public sealed record EnforcePositivePayCutoffDefaultsCommand : IRequest<PositivePayCutoffEnforcementResultDto>;

public sealed class EnforcePositivePayCutoffDefaultsCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    IPositivePayExceptionRepository exceptionRepository,
    IBatchFileGenerator<PositivePayDecisionInstruction> decisionGenerator,
    IPgpCryptoService pgpCryptoService,
    IBankSftpTransport sftpTransport,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork)
    : IRequestHandler<EnforcePositivePayCutoffDefaultsCommand, PositivePayCutoffEnforcementResultDto>
{
    public async Task<PositivePayCutoffEnforcementResultDto> Handle(
        EnforcePositivePayCutoffDefaultsCommand request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var nowUtc = timeProvider.GetUtcNow();
        var overdue = await exceptionRepository.ListPendingPastAutoDefaultAsync(tenantId, nowUtc, ct);
        var autoReturned = new List<Domain.Aggregates.PositivePayException>();

        foreach (var ex in overdue)
        {
            if (ex.TryAutoReturnAtCutoff(nowUtc))
            {
                autoReturned.Add(ex);
            }
        }

        if (autoReturned.Count == 0)
        {
            return new PositivePayCutoffEnforcementResultDto(0, null, []);
        }

        var batchId = $"PPAY-AUTODEF-{nowUtc:yyyyMMddHHmmss}";
        var generated = decisionGenerator.Generate(
            batchId,
            'Z',
            nowUtc,
            autoReturned.Select(e => new PositivePayDecisionInstruction(
                e.BankItemReference,
                e.InstrumentKind.ToString(),
                e.PresentedSerialOrCompanyId,
                e.PresentedAmount,
                "RETURN",
                "system-positive-pay-cutoff-watchdog",
                e.DecisionNotes ?? "FAIL_CLOSED_CUTOFF_DEFAULT")).ToList());

        var encrypted = await pgpCryptoService.EncryptAndSignAsync(
            generated.PlaintextFileName,
            generated.PlaintextUtf8Bytes,
            "bank-positive-pay-recipient",
            ct);

        await sftpTransport.UploadAtomicWithChecksumAsync("outbound/positive-pay/decisions", encrypted, ct);
        await unitOfWork.SaveChangesAsync(ct);

        foreach (var ex in autoReturned)
        {
            if (ex.ExceptionTicketId.HasValue)
            {
                await exceptionTicketService.ResolveAsync(
                    ex.ExceptionTicketId.Value,
                    tenantId,
                    "AUTO_RETURNED_AT_CUTOFF",
                    ex.DecisionNotes,
                    "system-positive-pay-cutoff-watchdog",
                    ct);
            }
        }

        return new PositivePayCutoffEnforcementResultDto(
            autoReturned.Count,
            encrypted.EncryptedFileName,
            autoReturned.Select(e => e.ToDto()).ToList());
    }
}
