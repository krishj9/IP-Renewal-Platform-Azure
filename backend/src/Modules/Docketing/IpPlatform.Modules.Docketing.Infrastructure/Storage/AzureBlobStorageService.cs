using System.Security.Cryptography;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using Microsoft.Extensions.Options;

namespace IpPlatform.Modules.Docketing.Infrastructure.Storage;

public sealed class AzureBlobStorageService(
    BlobServiceClient blobServiceClient,
    IOptions<BlobStorageOptions> options) : IFileStorageService
{
    private readonly BlobStorageOptions _options = options.Value;
    private readonly SemaphoreSlim _containerInitLock = new(1, 1);
    private bool _containerEnsured;

    public async Task<StoredBlobResult> UploadAsync(
        Guid tenantId,
        string ownerType,
        Guid documentId,
        Stream content,
        string contentType,
        CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required for blob upload.", httpStatusCode: 400);
        }

        var containerClient = await GetContainerClientAsync(ct);

        var normalizedOwnerType = ownerType.Trim().ToLowerInvariant();
        var blobName = $"tenants/{tenantId:N}/{normalizedOwnerType}/{documentId:N}.pdf";
        var blobClient = containerClient.GetBlobClient(blobName);

        // Compute SHA-256 and buffer length in a single pass.
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var uploadBuffer = new MemoryStream();
        var chunk = new byte[81920];
        int bytesRead;
        while ((bytesRead = await content.ReadAsync(chunk, ct)) > 0)
        {
            hasher.AppendData(chunk, 0, bytesRead);
            await uploadBuffer.WriteAsync(chunk.AsMemory(0, bytesRead), ct);
        }

        var sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
        var fileSizeBytes = uploadBuffer.Length;
        uploadBuffer.Position = 0;

        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tenant_id"] = tenantId.ToString("N"),
                ["owner_type"] = normalizedOwnerType,
                ["document_id"] = documentId.ToString("N"),
                ["sha256"] = sha256Hex
            }
        };

        await blobClient.UploadAsync(uploadBuffer, uploadOptions, ct);

        return new StoredBlobResult(blobClient.Uri.ToString(), sha256Hex, fileSizeBytes);
    }

    public async Task<DownloadedBlobResult?> DownloadAsync(
        Guid tenantId,
        string blobUri,
        CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(blobUri))
        {
            return null;
        }

        var blobName = ExtractBlobName(blobUri);
        var expectedPrefix = $"tenants/{tenantId:N}/";

        // Defense-in-depth tenant isolation at the storage layer.
        if (blobName is null || !blobName.StartsWith(expectedPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var containerClient = blobServiceClient.GetBlobContainerClient(_options.ContainerName);
        var blobClient = containerClient.GetBlobClient(blobName);

        try
        {
            var response = await blobClient.DownloadStreamingAsync(cancellationToken: ct);
            var details = response.Value.Details;
            var contentType = string.IsNullOrWhiteSpace(details.ContentType)
                ? "application/pdf"
                : details.ContentType;

            return new DownloadedBlobResult(response.Value.Content, contentType, details.ContentLength);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    private async Task<BlobContainerClient> GetContainerClientAsync(CancellationToken ct)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(_options.ContainerName);
        if (!_options.CreateContainerIfNotExists || _containerEnsured)
        {
            return containerClient;
        }

        await _containerInitLock.WaitAsync(ct);
        try
        {
            if (!_containerEnsured)
            {
                await containerClient.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
                _containerEnsured = true;
            }
        }
        finally
        {
            _containerInitLock.Release();
        }

        return containerClient;
    }

    private string? ExtractBlobName(string blobUri)
    {
        if (!Uri.TryCreate(blobUri, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var containerIndex = Array.FindIndex(
            segments,
            s => string.Equals(s, _options.ContainerName, StringComparison.Ordinal));

        if (containerIndex < 0 || containerIndex + 1 >= segments.Length)
        {
            return null;
        }

        var relativePath = Uri.UnescapeDataString(string.Join('/', segments[(containerIndex + 1)..]));
        if (relativePath.Contains("..", StringComparison.Ordinal) ||
            relativePath.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        return relativePath;
    }
}
