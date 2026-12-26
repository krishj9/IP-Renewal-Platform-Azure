namespace IpPlatform.Modules.Docketing.Infrastructure.Storage;

public sealed class BlobStorageOptions
{
    public const string SectionName = "AzureBlob";

    public string? ConnectionString { get; set; }
    public string? AccountName { get; set; }
    public string? ServiceUri { get; set; }
    public string ContainerName { get; set; } = "ip-documents";
    public bool CreateContainerIfNotExists { get; set; } = true;
}
