using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Application.Ports;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence;

public sealed class TenancyUnitOfWork(TenancyDbContext dbContext)
    : UnitOfWorkBase<TenancyDbContext>(dbContext), ITenancyUnitOfWork;
