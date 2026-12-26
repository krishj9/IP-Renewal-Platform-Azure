using Azure.Identity;
using Azure.Storage.Blobs;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence.Repositories;
using IpPlatform.Modules.Docketing.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IpPlatform.Modules.Docketing.Infrastructure;

public static class DocketingModuleExtensions
{
    public static IServiceCollection AddDocketingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        services.AddScoped<AuditSaveChangesInterceptor>();

        services.AddDbContext<DocketingDbContext>((sp, options) =>
        {
            var auditInterceptor = sp.GetRequiredService<AuditSaveChangesInterceptor>();
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", DocketingDbContext.Schema))
                .AddInterceptors(auditInterceptor);
        });

        var blobSection = configuration.GetSection(BlobStorageOptions.SectionName);
        var blobOptions = new BlobStorageOptions
        {
            ConnectionString = blobSection["ConnectionString"],
            AccountName = blobSection["AccountName"],
            ServiceUri = blobSection["ServiceUri"],
            ContainerName = string.IsNullOrWhiteSpace(blobSection["ContainerName"])
                ? "ip-documents"
                : blobSection["ContainerName"]!,
            CreateContainerIfNotExists = bool.TryParse(blobSection["CreateContainerIfNotExists"], out var createIfMissing)
                ? createIfMissing
                : true
        };

        services.Configure<BlobStorageOptions>(options =>
        {
            options.ConnectionString = blobOptions.ConnectionString;
            options.AccountName = blobOptions.AccountName;
            options.ServiceUri = blobOptions.ServiceUri;
            options.ContainerName = blobOptions.ContainerName;
            options.CreateContainerIfNotExists = blobOptions.CreateContainerIfNotExists;
        });

        services.AddSingleton(_ =>
        {
            if (!string.IsNullOrWhiteSpace(blobOptions.ConnectionString))
            {
                return new BlobServiceClient(blobOptions.ConnectionString);
            }

            if (!string.IsNullOrWhiteSpace(blobOptions.ServiceUri))
            {
                return new BlobServiceClient(new Uri(blobOptions.ServiceUri), new DefaultAzureCredential());
            }

            if (!string.IsNullOrWhiteSpace(blobOptions.AccountName))
            {
                var uri = new Uri($"https://{blobOptions.AccountName}.blob.core.windows.net");
                return new BlobServiceClient(uri, new DefaultAzureCredential());
            }

            throw new InvalidOperationException(
                "AzureBlob storage is not configured. Provide AzureBlob:ConnectionString (local Azurite) or AzureBlob:AccountName / AzureBlob:ServiceUri (Azure/AKS).");
        });

        services.AddScoped<IIpAssetRepository, IpAssetRepository>();
        services.AddScoped<IDocketEventRepository, DocketEventRepository>();
        services.AddScoped<IDocumentAttachmentRepository, DocumentAttachmentRepository>();
        services.AddScoped<IDocketingUnitOfWork, DocketingUnitOfWork>();
        services.AddScoped<IDocumentAttachmentRecorder, DocumentAttachmentRecorder>();
        services.AddSingleton<IFileStorageService, AzureBlobStorageService>();

        return services;
    }
}
