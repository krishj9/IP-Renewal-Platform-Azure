using IpPlatform.BuildingBlocks.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence;

public sealed class TenancyDbContextFactory : IDesignTimeDbContextFactory<TenancyDbContext>
{
    public TenancyDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<TenancyDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TenancyDbContext.Schema));
        return new TenancyDbContext(optionsBuilder.Options, new DesignTimeRequestContext());
    }

    private sealed class DesignTimeRequestContext : IRequestContext
    {
        public Guid? TenantId => null;
        public string ActorId => "design-time";
        public string Role => "SYSTEM";
        public string CorrelationId => "design-time";
    }
}
