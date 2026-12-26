using System.Text;
using Microsoft.Extensions.Options;
using MockBank.Application.Ports;
using Renci.SshNet;

namespace MockBank.Infrastructure.Sftp;

public sealed class SshNetMockBankSftpClient(IOptions<MockBankSftpOptions> options) : ISftpFileClient
{
    private readonly MockBankSftpOptions _opts = options.Value;

    public Task<IReadOnlyList<string>> ListFilesAsync(string subDirectory, string extensionFilter, CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var dir = CombineRemote(_opts.RootDirectory, subDirectory);
                if (!client.Exists(dir))
                {
                    return [];
                }

                return client.ListDirectory(dir)
                    .Where(f => !f.IsDirectory &&
                                !f.Name.StartsWith('.') &&
                                (string.IsNullOrWhiteSpace(extensionFilter) ||
                                 f.Name.EndsWith(extensionFilter, StringComparison.OrdinalIgnoreCase)))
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

    public Task<SftpInboundFile> DownloadAndArchiveWithChecksumAsync(
        string remotePath,
        string archiveSubDirectory,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                using var ms = new MemoryStream();
                client.DownloadFile(remotePath, ms);
                var bytes = ms.ToArray();

                string? expectedSha = null;
                var shaPath = $"{remotePath}.sha256";
                if (client.Exists(shaPath))
                {
                    using var shaMs = new MemoryStream();
                    client.DownloadFile(shaPath, shaMs);
                    var raw = Encoding.ASCII.GetString(shaMs.ToArray()).Trim();
                    expectedSha = raw.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                }

                var fileName = Path.GetFileName(remotePath);
                var archiveDir = CombineRemote(_opts.RootDirectory, archiveSubDirectory);
                EnsureDirectoryRecursive(client, archiveDir);

                var archivedPath = CombineRemote(archiveDir, fileName);
                if (client.Exists(archivedPath))
                {
                    client.DeleteFile(archivedPath);
                }

                client.RenameFile(remotePath, archivedPath);

                if (client.Exists(shaPath))
                {
                    var archivedSha = CombineRemote(archiveDir, $"{fileName}.sha256");
                    if (client.Exists(archivedSha))
                    {
                        client.DeleteFile(archivedSha);
                    }

                    client.RenameFile(shaPath, archivedSha);
                }

                return new SftpInboundFile(remotePath, fileName, bytes, expectedSha);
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

    public Task UploadAtomicWithChecksumAsync(
        string targetSubDirectory,
        EncryptedSftpPayload payload,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            using var client = CreateAndConnect();
            try
            {
                var targetDir = CombineRemote(_opts.RootDirectory, targetSubDirectory);
                var tmpDir = CombineRemote(targetDir, ".tmp");
                EnsureDirectoryRecursive(client, tmpDir);

                var partPath = CombineRemote(tmpDir, $"{payload.FileName}.part");
                var finalPath = CombineRemote(targetDir, payload.FileName);
                var shaPath = CombineRemote(targetDir, $"{payload.FileName}.sha256");

                using (var payloadStream = new MemoryStream(payload.CiphertextBytes))
                {
                    client.UploadFile(payloadStream, partPath, canOverride: true);
                }

                if (client.Exists(finalPath))
                {
                    client.DeleteFile(finalPath);
                }

                client.RenameFile(partPath, finalPath);

                var checksumContent = $"{payload.CiphertextSha256Hex}  {payload.FileName}\n";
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

    public Task<bool> CheckConnectivityAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            try
            {
                using var client = CreateAndConnect();
                var ok = client.IsConnected;
                if (ok)
                {
                    client.Disconnect();
                }
                return ok;
            }
            catch
            {
                return false;
            }
        }, ct);
    }

    private SftpClient CreateAndConnect()
    {
        var client = new SftpClient(_opts.Host, _opts.Port, _opts.Username, _opts.Password);
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
        client.Connect();
        return client;
    }

    private static string CombineRemote(string root, string sub)
    {
        var cleanRoot = root.TrimEnd('/');
        var cleanSub = sub.Trim('/');
        return string.IsNullOrEmpty(cleanSub) ? cleanRoot : $"{cleanRoot}/{cleanSub}";
    }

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
