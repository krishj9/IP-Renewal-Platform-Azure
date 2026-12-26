using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Application.Ports;

namespace IpPlatform.Modules.Docketing.Infrastructure.Persistence;

public sealed class DocketingUnitOfWork(DocketingDbContext dbContext)
    : UnitOfWorkBase<DocketingDbContext>(dbContext), IDocketingUnitOfWork;
