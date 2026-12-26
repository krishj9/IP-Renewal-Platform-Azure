using System.Text;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;
using Microsoft.Extensions.Options;
using Renci.SshNet;

namespace IpPlatform.Modules.Payments.Infrastructure.Sftp;

/// <summary>
/// Atomic SSH.NET SFTP transport that auto-provisions nested subdirectories under SftpOptions.UploadDirectory
/// (/upload/outbound/nacha, /upload/outbound/vcard, /upload/inbound/..., /upload/archive/...) so both
/// local Docker Compose and Testcontainers atmoz/sftp work identically with zero custom SFTP images.
/// </summary>
public sealed class SshNetBankSftpTransport(IOptions<SftpOptions> sftpOptions) : IBankSftpTransport
{
    private readonly SftpOptions _sftp = sftpOptions.Value;

    public async Task UploadAtomicWithChecksumAsync(
        string targetSubDirectory,
        EncryptedBatchPayload payload,
        CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var targetDir = CombineRemote(_sftp.UploadDirectory, targetSubDirectory);
                var tmpDir = CombineRemote(targetDir, ".tmp");
                EnsureDirectoryRecursive(client, tmpDir);

                var partPath = CombineRemote(tmpDir, $"{payload.EncryptedFileName}.part");
                var finalPath = CombineRemote(targetDir, payload.EncryptedFileName);
                var shaPath = CombineRemote(targetDir, $"{payload.EncryptedFileName}.sha256");

                using (var payloadStream = new MemoryStream(payload.CiphertextBytes))
                {
                    client.UploadFile(payloadStream, partPath, canOverride: true);
                }

                if (client.Exists(finalPath))
                {
                    client.DeleteFile(finalPath);
                }

                client.RenameFile(partPath, finalPath);

                var checksumContent = $"{payload.CiphertextSha256Hex}  {payload.EncryptedFileName}\n";
                using var shaStream = new MemoryStream(Encoding.ASCII.GetBytes(checksumContent));
                client.UploadFile(shaStream, shaPath, canOverride: true);
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }

    public async Task<IReadOnlyList<string>> ListInboundFilesAsync(
        string inboundSubDirectory,
        string fileExtensionFilter,
        CancellationToken ct = default)
    {
        return await Task.Run<IReadOnlyList<string>>(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var dir = CombineRemote(_sftp.UploadDirectory, inboundSubDirectory);
                if (!client.Exists(dir))
                {
                    return [];
                }

                return client.ListDirectory(dir)
                    .Where(f => !f.IsDirectory && !f.Name.StartsWith('.') &&
                                (string.IsNullOrWhiteSpace(fileExtensionFilter) ||
                                 f.Name.EndsWith(fileExtensionFilter, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => f.FullName)
                    .ToList();
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }

    public async Task<byte[]> DownloadAndArchiveAsync(
        string inboundFilePath,
        string archiveSubDirectory,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                using var ms = new MemoryStream();
                client.DownloadFile(inboundFilePath, ms);
                var bytes = ms.ToArray();

                var archiveDir = CombineRemote(_sftp.UploadDirectory, archiveSubDirectory);
                EnsureDirectoryRecursive(client, archiveDir);
                var fileName = Path.GetFileName(inboundFilePath);
                var archivePath = CombineRemote(archiveDir, $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}_{fileName}");
                if (client.Exists(archivePath))
                {
                    client.DeleteFile(archivePath);
                }

                client.RenameFile(inboundFilePath, archivePath);
                return bytes;
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }

    public async Task<bool> FileExistsAsync(string relativeFilePath, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var full = CombineRemote(_sftp.UploadDirectory, relativeFilePath);
                return client.Exists(full);
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }

    public async Task<byte[]> ReadFileRawAsync(string relativeFilePath, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var full = CombineRemote(_sftp.UploadDirectory, relativeFilePath);
                using var ms = new MemoryStream();
                client.DownloadFile(full, ms);
                return ms.ToArray();
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }

    private SftpClient CreateAndConnect()
    {
        var client = new SftpClient(_sftp.Host, _sftp.Port, _sftp.Username, _sftp.Password);
        client.Connect();
        return client;
    }

    private static string CombineRemote(string left, string right) =>
        $"{left.TrimEnd('/')}/{right.TrimStart('/')}";

    private static void EnsureDirectoryRecursive(SftpClient client, string fullPath)
    {
        var segments = fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        foreach (var seg in segments)
        {
            current = $"{current}/{seg}";
            if (!client.Exists(current))
            {
                client.CreateDirectory(current);
            }
        }
    }
}
