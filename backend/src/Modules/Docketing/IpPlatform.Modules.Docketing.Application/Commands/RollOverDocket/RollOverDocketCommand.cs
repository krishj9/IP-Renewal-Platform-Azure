using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Domain.Services;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Commands.RollOverDocket;

public sealed record RollOverDocketCommand(
    Guid TenantId,
    Guid AssetId,
    string CompletedWindowLabel,
    DateOnly CompletedDueDate) : IRequest<Guid?>;

public sealed class RollOverDocketCommandHandler(
    IIpAssetRepository assetRepository,
    IDocketEventRepository docketEventRepository,
    IDocketingUnitOfWork unitOfWork)
    : IRequestHandler<RollOverDocketCommand, Guid?>
{
    public async Task<Guid?> Handle(RollOverDocketCommand command, CancellationToken ct)
    {
        var asset = await assetRepository.GetByIdAsync(command.AssetId, command.TenantId, ct);
        if (asset is null)
        {
            return null;
        }

        var nextEvent = DeterministicDeadlineCalculator.CalculateNextWindow(
            asset,
            command.CompletedWindowLabel,
            command.CompletedDueDate,
            DateTimeOffset.UtcNow);

        if (nextEvent is null)
        {
            return null;
        }

        var existing = await docketEventRepository.ListByAssetIdsAsync(command.TenantId, [asset.Id], ct);
        if (existing.Any(e => string.Equals(e.WindowLabel, nextEvent.WindowLabel, StringComparison.OrdinalIgnoreCase)))
        {
            return existing.First(e => string.Equals(e.WindowLabel, nextEvent.WindowLabel, StringComparison.OrdinalIgnoreCase)).Id;
        }

        await docketEventRepository.AddAsync(nextEvent, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return nextEvent.Id;
    }
}
