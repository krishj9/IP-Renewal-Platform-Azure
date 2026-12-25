using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using IpPlatform.BuildingBlocks.Application.Abstractions;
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

    public string ConnectionString => _postgres.GetConnectionString();
    public string RabbitHost => _rabbitMq.Hostname;
    public ushort RabbitPort => _rabbitMq.GetMappedPublicPort(5672);

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbitMq.StartAsync());
    }

    public async Task DisposeAsync()
    {
        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _rabbitMq.DisposeAsync().AsTask());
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
