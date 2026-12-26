using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.ResolveSuspenseEntry;

public sealed record ResolveSuspenseEntryCommand(
    Guid SuspenseEntryId,
    string ResolutionStatus,
    string Notes) : IRequest<SuspenseLedgerEntryDto>;

public sealed class ResolveSuspenseEntryCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    ISuspenseLedgerRepository suspenseRepository,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<ResolveSuspenseEntryCommand, SuspenseLedgerEntryDto>
{
    public async Task<SuspenseLedgerEntryDto> Handle(ResolveSuspenseEntryCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (!Enum.TryParse<SuspenseEntryStatus>(request.ResolutionStatus?.Trim(), ignoreCase: true, out var targetStatus))
        {
            throw new DomainException("INVALID_SUSPENSE_RESOLUTION", "ResolutionStatus must be ALLOCATED or WRITTEN_OFF.", 400);
        }

        var entry = await suspenseRepository.GetByIdAsync(request.SuspenseEntryId, tenantId, ct);
        if (entry is null)
        {
            throw new DomainException("SUSPENSE_ENTRY_NOT_FOUND", "Suspense ledger entry was not found for this tenant.", 404);
        }

        entry.Resolve(targetStatus, request.Notes, requestContext.ActorId, requestContext.Role, timeProvider.GetUtcNow());
        await unitOfWork.SaveChangesAsync(ct);

        if (entry.ExceptionTicketId.HasValue)
        {
            await exceptionTicketService.ResolveAsync(
                entry.ExceptionTicketId.Value,
                tenantId,
                $"SUSPENSE_{targetStatus}",
                entry.ResolutionNotes,
                requestContext.ActorId,
                ct);
        }

        return entry.ToDto();
    }
}
