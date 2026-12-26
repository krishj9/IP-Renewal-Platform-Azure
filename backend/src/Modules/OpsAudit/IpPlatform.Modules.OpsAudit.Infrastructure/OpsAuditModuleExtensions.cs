using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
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

        services.AddScoped<AuditSaveChangesInterceptor>();

        services.AddDbContext<OpsAuditDbContext>((sp, options) =>
        {
            var auditInterceptor = sp.GetRequiredService<AuditSaveChangesInterceptor>();
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", OpsAuditDbContext.Schema))
                .AddInterceptors(auditInterceptor);
        });

        services.AddScoped<IAuditEntryWriter, SqlAuditEntryWriter>();
        services.AddScoped<IAuditEntryRepository, AuditEntryRepository>();
        services.AddScoped<IExceptionTicketRepository, ExceptionTicketRepository>();
        services.AddScoped<IExceptionTicketService, ExceptionTicketService>();

        return services;
    }
}
