using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MockBank.Application.Ports;
using MockBank.Application.Services;
using MockBank.Infrastructure.Persistence;
using MockBank.Infrastructure.Security;
using MockBank.Infrastructure.Sftp;
using MockBank.Infrastructure.Webhooks;

namespace MockBank.Infrastructure;

public static class MockBankInfrastructureExtensions
{
    public static IServiceCollection AddMockBankGateway(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var dbProvider = configuration["Database:Provider"]?.Trim() ?? "Postgres";
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        if (string.Equals(dbProvider, "Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var sqliteCs = string.IsNullOrWhiteSpace(connectionString)
                ? "Data Source=mock-bank-gateway.db"
                : connectionString;
            services.AddDbContext<MockBankDbContext>(o => o.UseSqlite(sqliteCs));
        }
        else
        {
            var pgCs = string.IsNullOrWhiteSpace(connectionString)
                ? "Host=localhost;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password"
                : connectionString;
            services.AddDbContext<MockBankDbContext>(o =>
                o.UseNpgsql(pgCs, npgsql =>
                    npgsql.MigrationsHistoryTable("__EFMigrationsHistory", MockBankDbContext.Schema)));
        }

        services.Configure<MockBankSftpOptions>(configuration.GetSection(MockBankSftpOptions.SectionName));
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<MockBankSftpOptions>>().Value);

        services.Configure<BankPgpOptions>(configuration.GetSection(BankPgpOptions.SectionName));
        services.Configure<WebhookSenderOptions>(configuration.GetSection(WebhookSenderOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IBankPgpService, BankPgpService>();
        services.AddSingleton<ISftpFileClient, SshNetMockBankSftpClient>();
        services.AddSingleton<BankBatchFileValidator>();
        services.AddSingleton<Bai2StatementBuilder>();

        services.AddHttpClient<IPlatformWebhookClient, HmacPlatformWebhookClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        services.AddScoped<IMockBankStore, EfMockBankStore>();
        services.AddScoped<MockBankGatewayService>();
        services.AddScoped<BankSftpBatchAndTreasuryService>();

        return services;
    }
}
