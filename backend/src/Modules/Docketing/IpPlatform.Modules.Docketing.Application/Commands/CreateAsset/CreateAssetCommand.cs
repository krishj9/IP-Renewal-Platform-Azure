using FluentValidation;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Services;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Commands.CreateAsset;

public sealed record CreateAssetCommand(
    string AssetType,
    string JurisdictionCode,
    string Title,
    string OfficialNumber,
    DateOnly GrantDate,
    DateOnly? FilingDate) : IRequest<CreateAssetResultDto>;

public sealed class CreateAssetCommandValidator : AbstractValidator<CreateAssetCommand>
{
    public CreateAssetCommandValidator()
    {
        RuleFor(x => x.AssetType)
            .NotEmpty()
            .Must(v => Enum.TryParse<AssetType>(v, ignoreCase: true, out _))
            .WithMessage("AssetType must be 'PATENT' or 'TRADEMARK'.");

        RuleFor(x => x.JurisdictionCode)
            .NotEmpty()
            .Matches("^[A-Za-z]{2}$")
            .WithMessage("JurisdictionCode must be a 2-letter code (e.g., US, EP, JP).");

        RuleFor(x => x.Title)
            .NotEmpty()
            .MaximumLength(250);

        RuleFor(x => x.OfficialNumber)
            .NotEmpty()
            .MaximumLength(64);

        RuleFor(x => x.GrantDate)
            .NotEqual(default(DateOnly))
            .WithMessage("GrantDate is required.");

        RuleFor(x => x)
            .Must(x => !x.FilingDate.HasValue || x.FilingDate.Value <= x.GrantDate)
            .WithMessage("FilingDate cannot be later than GrantDate.");
    }
}

public sealed class CreateAssetCommandHandler(
    IRequestContext requestContext,
    IIpAssetRepository assetRepository,
    IDocketEventRepository docketEventRepository,
    IDocketingUnitOfWork unitOfWork,
    IValidator<CreateAssetCommand> validator)
    : IRequestHandler<CreateAssetCommand, CreateAssetResultDto>
{
    public async Task<CreateAssetResultDto> Handle(CreateAssetCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to create an IP asset.",
                httpStatusCode: 403);
        }

        if (!string.Equals(requestContext.Role, Roles.IpManager, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Creating an IP asset requires role '{Roles.IpManager}'.",
                httpStatusCode: 403);
        }

        var validation = await validator.ValidateAsync(command, ct);
        if (!validation.IsValid)
        {
            var message = string.Join(" ", validation.Errors.Select(e => e.ErrorMessage));
            throw new DomainException("VALIDATION_FAILED", message, httpStatusCode: 400);
        }

        var assetType = Enum.Parse<AssetType>(command.AssetType.Trim(), ignoreCase: true);
        var jurisdiction = JurisdictionCode.Create(command.JurisdictionCode);
        var normalizedOfficialNumber = command.OfficialNumber.Trim().ToUpperInvariant();

        if (await assetRepository.ExistsByOfficialNumberAsync(tenantId, jurisdiction.Value, normalizedOfficialNumber, ct))
        {
            throw new DomainException(
                "ASSET_ALREADY_EXISTS",
                $"Asset '{jurisdiction.Value}-{normalizedOfficialNumber}' already exists for this tenant.",
                httpStatusCode: 409);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var asOfDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);

        var asset = IpAsset.Create(
            tenantId,
            assetType,
            jurisdiction,
            command.Title,
            normalizedOfficialNumber,
            command.GrantDate,
            command.FilingDate,
            nowUtc);

        var calculatedEvents = DeterministicDeadlineCalculator.CalculateInitialEvents(asset, asOfDate, nowUtc);

        await assetRepository.AddAsync(asset, ct);
        await docketEventRepository.AddRangeAsync(calculatedEvents, ct);

        // Single atomic transaction: IpAsset + DocketEvents + ops.audit_entries
        await unitOfWork.SaveChangesAsync(ct);

        var eventDtos = calculatedEvents
            .OrderBy(e => e.Window.DueDate)
            .Select(e => e.ToDto())
            .ToList();

        return new CreateAssetResultDto(asset.ToDto(eventDtos, []));
    }
}
