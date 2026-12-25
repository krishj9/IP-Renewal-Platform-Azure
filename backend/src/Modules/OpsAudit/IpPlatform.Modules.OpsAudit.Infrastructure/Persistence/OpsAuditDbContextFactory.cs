using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;

public sealed class OpsAuditDbContextFactory : IDesignTimeDbContextFactory<OpsAuditDbContext>
{
    public OpsAuditDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<OpsAuditDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", OpsAuditDbContext.Schema));
        return new OpsAuditDbContext(optionsBuilder.Options);
    }
}
