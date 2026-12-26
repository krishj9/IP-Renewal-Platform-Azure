using IpPlatform.BuildingBlocks.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence;

public sealed class PaymentsDbContextFactory : IDesignTimeDbContextFactory<PaymentsDbContext>
{
    public PaymentsDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<PaymentsDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PaymentsDbContext.Schema));
        return new PaymentsDbContext(optionsBuilder.Options, new DesignTimeRequestContext());
    }

    private sealed class DesignTimeRequestContext : IRequestContext
    {
        public Guid? TenantId => null;
        public string ActorId => "design-time";
        public string Role => "SYSTEM";
        public string CorrelationId => "design-time";
    }
}
