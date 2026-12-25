using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Application.Ports;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IpPlatform.Modules.Tenancy.Infrastructure;

public static class TenancyModuleExtensions
{
    public static IServiceCollection AddTenancyModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        services.AddScoped<AuditSaveChangesInterceptor>();

        services.AddDbContext<TenancyDbContext>((sp, options) =>
        {
            var auditInterceptor = sp.GetRequiredService<AuditSaveChangesInterceptor>();
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TenancyDbContext.Schema))
                .AddInterceptors(auditInterceptor);
        });

        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<ISoftwareInvoiceRepository, SoftwareInvoiceRepository>();
        services.AddScoped<ITenancyUnitOfWork, TenancyUnitOfWork>();

        return services;
    }
}
