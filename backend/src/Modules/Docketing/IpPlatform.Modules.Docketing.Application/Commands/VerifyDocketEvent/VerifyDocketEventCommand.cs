using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Commands.VerifyDocketEvent;

public sealed record VerifyDocketEventCommand(Guid DocketEventId) : IRequest<VerifyDocketEventResultDto>;

public sealed class VerifyDocketEventCommandHandler(
    IRequestContext requestContext,
    IIpAssetRepository assetRepository,
    IDocketEventRepository docketEventRepository,
    IDocketingUnitOfWork unitOfWork)
    : IRequestHandler<VerifyDocketEventCommand, VerifyDocketEventResultDto>
{
    public async Task<VerifyDocketEventResultDto> Handle(VerifyDocketEventCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to verify a docket event.",
                httpStatusCode: 403);
        }

        if (!string.Equals(requestContext.Role, Roles.IpManager, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Verifying a docket deadline requires role '{Roles.IpManager}'.",
                httpStatusCode: 403);
        }

        var docketEvent = await docketEventRepository.GetByIdAsync(command.DocketEventId, tenantId, ct);
        if (docketEvent is null)
        {
            throw new DomainException(
                "DOCKET_EVENT_NOT_FOUND",
                "Docket event was not found for this tenant.",
                httpStatusCode: 404);
        }

        var asset = await assetRepository.GetByIdAsync(docketEvent.AssetId, tenantId, ct);
        if (asset is null)
        {
            throw new DomainException(
                "ASSET_NOT_FOUND",
                "Associated IP asset was not found for this tenant.",
                httpStatusCode: 404);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        docketEvent.Verify(requestContext.ActorId, nowUtc);

        var outboxEventId = Guid.CreateVersion7();
        await unitOfWork.EnqueueAsync(new DocketEventVerifiedIntegrationEvent(
            outboxEventId,
            tenantId,
            docketEvent.Id,
            asset.Id,
            asset.AssetType.ToString(),
            asset.Jurisdiction.Value,
            docketEvent.WindowLabel,
            docketEvent.Window.DueDate,
            docketEvent.Window.GraceEndDate,
            docketEvent.RuleVersion.Value,
            requestContext.ActorId,
            nowUtc), ct);

        // Single atomic transaction: DocketEvent update + OutboxMessage + ops.audit_entries (DOCKET_EVENT_VERIFIED)
        await unitOfWork.SaveChangesAsync(ct);

        return new VerifyDocketEventResultDto(docketEvent.ToDto(), outboxEventId);
    }
}
