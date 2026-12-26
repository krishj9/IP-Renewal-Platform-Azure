using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using Testcontainers.Azurite;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace IpPlatform.IntegrationTests.Fixtures;

public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("ip_platform_test")
        .WithUsername("ip_test")
        .WithPassword("ip_test_password")
        .Build();

    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3-management-alpine")
        .WithUsername("guest")
        .WithPassword("guest")
        .Build();

    private readonly AzuriteContainer _azurite = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
        .Build();

    private readonly IContainer _sftp = new ContainerBuilder("atmoz/sftp:latest")
        .WithCommand("pto_bulk:pto_local_pass:1001:1001:upload")
        .WithPortBinding(22, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(22))
        .Build();

    public string ConnectionString => _postgres.GetConnectionString();
    public string RabbitHost => _rabbitMq.Hostname;
    public ushort RabbitPort => _rabbitMq.GetMappedPublicPort(5672);
    public string AzuriteConnectionString => _azurite.GetConnectionString();
    public string SftpHost => _sftp.Hostname;
    public ushort SftpPort => _sftp.GetMappedPublicPort(22);

    public async Task InitializeAsync()
    {
        await Task.WhenAll(
            _postgres.StartAsync(),
            _rabbitMq.StartAsync(),
            _azurite.StartAsync(),
            _sftp.StartAsync());
    }

    public async Task DisposeAsync()
    {
        await Task.WhenAll(
            _postgres.DisposeAsync().AsTask(),
            _rabbitMq.DisposeAsync().AsTask(),
            _azurite.DisposeAsync().AsTask(),
            _sftp.DisposeAsync().AsTask());
    }

    public ApiWebApplicationFactory CreateFactory(Action<IServiceCollection>? configureServices = null) =>
        new(this, configureServices);
}

public sealed class ApiWebApplicationFactory(
    IntegrationTestFixture fixture,
    Action<IServiceCollection>? configureServices = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", fixture.ConnectionString);
        builder.UseSetting("RabbitMq:Host", fixture.RabbitHost);
        builder.UseSetting("RabbitMq:Port", fixture.RabbitPort.ToString());
        builder.UseSetting("RabbitMq:Username", "guest");
        builder.UseSetting("RabbitMq:Password", "guest");
        builder.UseSetting("AzureBlob:ConnectionString", fixture.AzuriteConnectionString);
        builder.UseSetting("AzureBlob:ContainerName", "ip-documents");
        builder.UseSetting("AzureBlob:CreateContainerIfNotExists", "true");
        builder.UseSetting("Sftp:Host", fixture.SftpHost);
        builder.UseSetting("Sftp:Port", fixture.SftpPort.ToString());
        builder.UseSetting("Sftp:Username", "pto_bulk");
        builder.UseSetting("Sftp:Password", "pto_local_pass");
        builder.UseSetting("Sftp:UploadDirectory", "/upload");
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");

        if (configureServices is not null)
        {
            builder.ConfigureServices(configureServices);
        }
    }
}

public sealed class ThrowingAuditEntryWriter : IAuditEntryWriter
{
    public Task WriteAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction? transaction,
        IReadOnlyCollection<IpPlatform.BuildingBlocks.Application.Models.AuditWriteRequest> entries,
        CancellationToken ct = default)
    {
        throw new InvalidOperationException("Simulated audit writer failure to verify transaction rollback.");
    }
}

public static class TestServiceCollectionExtensions
{
    public static void ReplaceAuditWriterWithFailure(this IServiceCollection services)
    {
        services.RemoveAll<IAuditEntryWriter>();
        services.AddScoped<IAuditEntryWriter, ThrowingAuditEntryWriter>();
    }
}

[CollectionDefinition("Integration")]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationTestFixture>;
