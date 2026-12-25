using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.OpsAudit.Application.Ports;
using IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IpPlatform.Modules.OpsAudit.Infrastructure;

public static class OpsAuditModuleExtensions
{
    public static IServiceCollection AddOpsAuditModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        services.AddDbContext<OpsAuditDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", OpsAuditDbContext.Schema));
        });

        services.AddScoped<IAuditEntryWriter, SqlAuditEntryWriter>();
        services.AddScoped<IAuditEntryRepository, AuditEntryRepository>();

        return services;
    }
}
