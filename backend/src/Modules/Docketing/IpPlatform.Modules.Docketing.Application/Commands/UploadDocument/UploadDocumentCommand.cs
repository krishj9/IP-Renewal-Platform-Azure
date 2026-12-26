using FluentValidation;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Commands.UploadDocument;

public sealed record UploadDocumentCommand(
    string OwnerType,
    Guid OwnerId,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    Stream Content) : IRequest<DocumentAttachmentDto>;

public sealed class UploadDocumentCommandValidator : AbstractValidator<UploadDocumentCommand>
{
    public UploadDocumentCommandValidator()
    {
        RuleFor(x => x.OwnerType)
            .NotEmpty()
            .Must(v => Enum.TryParse<DocumentOwnerType>(v, ignoreCase: true, out _))
            .WithMessage("OwnerType must be 'ASSET' or 'PTO_TRANSACTION'.");

        RuleFor(x => x.OwnerId)
            .NotEqual(Guid.Empty)
            .WithMessage("OwnerId is required.");

        RuleFor(x => x.FileName)
            .NotEmpty()
            .MaximumLength(255);

        RuleFor(x => x.ContentType)
            .Must(v => string.Equals(v?.Trim(), DocumentAttachment.PdfContentType, StringComparison.OrdinalIgnoreCase))
            .WithMessage("Only 'application/pdf' files are accepted.");

        RuleFor(x => x.FileSizeBytes)
            .GreaterThan(0)
            .LessThanOrEqualTo(DocumentAttachment.MaxFileSizeBytes)
            .WithMessage($"File size must be between 1 byte and {DocumentAttachment.MaxFileSizeBytes / (1024 * 1024)} MB.");
    }
}

public sealed class UploadDocumentCommandHandler(
    IRequestContext requestContext,
    IIpAssetRepository assetRepository,
    IDocumentAttachmentRepository documentRepository,
    IFileStorageService fileStorageService,
    IDocketingUnitOfWork unitOfWork,
    IValidator<UploadDocumentCommand> validator)
    : IRequestHandler<UploadDocumentCommand, DocumentAttachmentDto>
{
    private static ReadOnlySpan<byte> PdfMagicBytes => "%PDF-"u8;

    public async Task<DocumentAttachmentDto> Handle(UploadDocumentCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to upload a document.",
                httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.IpManager or Roles.PlatformOps))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Uploading a document requires role '{Roles.IpManager}' or '{Roles.PlatformOps}'.",
                httpStatusCode: 403);
        }

        var validation = await validator.ValidateAsync(command, ct);
        if (!validation.IsValid)
        {
            var message = string.Join(" ", validation.Errors.Select(e => e.ErrorMessage));
            throw new DomainException("VALIDATION_FAILED", message, httpStatusCode: 400);
        }

        var ownerType = Enum.Parse<DocumentOwnerType>(command.OwnerType.Trim(), ignoreCase: true);

        if (ownerType == DocumentOwnerType.ASSET)
        {
            var asset = await assetRepository.GetByIdAsync(command.OwnerId, tenantId, ct);
            if (asset is null)
            {
                throw new DomainException(
                    "ASSET_NOT_FOUND",
                    "Target IP asset was not found for this tenant.",
                    httpStatusCode: 404);
            }
        }

        // Copy into a bounded memory stream so we can validate PDF magic bytes and rewind reliably.
        await using var buffer = new MemoryStream();
        await CopyBoundedAsync(command.Content, buffer, DocumentAttachment.MaxFileSizeBytes, ct);

        if (buffer.Length < PdfMagicBytes.Length)
        {
            throw new DomainException("INVALID_PDF_CONTENT", "Uploaded file is not a valid PDF document.", httpStatusCode: 400);
        }

        buffer.Position = 0;
        var header = new byte[PdfMagicBytes.Length];
        _ = await buffer.ReadAsync(header, ct);
        if (!header.AsSpan().SequenceEqual(PdfMagicBytes))
        {
            throw new DomainException("INVALID_PDF_CONTENT", "Uploaded file does not have a valid PDF header (%PDF-).", httpStatusCode: 400);
        }

        buffer.Position = 0;
        var documentId = Guid.CreateVersion7();

        var stored = await fileStorageService.UploadAsync(
            tenantId,
            ownerType.ToString(),
            documentId,
            buffer,
            DocumentAttachment.PdfContentType,
            ct);

        var attachment = DocumentAttachment.Create(
            documentId,
            tenantId,
            ownerType,
            command.OwnerId,
            command.FileName,
            DocumentAttachment.PdfContentType,
            stored.FileSizeBytes,
            stored.BlobUri,
            stored.Sha256Hash,
            requestContext.ActorId,
            DateTimeOffset.UtcNow);

        await documentRepository.AddAsync(attachment, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return attachment.ToDto();
    }

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        CancellationToken ct)
    {
        var temp = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(temp, ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new DomainException(
                    "INVALID_FILE_SIZE",
                    $"PDF file size cannot exceed {maxBytes / (1024 * 1024)} MB.",
                    httpStatusCode: 400);
            }

            await destination.WriteAsync(temp.AsMemory(0, read), ct);
        }

        if (total == 0)
        {
            throw new DomainException("INVALID_FILE_SIZE", "Uploaded PDF file is empty.", httpStatusCode: 400);
        }
    }
}
