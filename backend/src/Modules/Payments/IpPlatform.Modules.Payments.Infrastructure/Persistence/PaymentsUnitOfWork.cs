using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Application.Ports;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence;

public sealed class PaymentsUnitOfWork(PaymentsDbContext dbContext)
    : UnitOfWorkBase<PaymentsDbContext>(dbContext), IPaymentsUnitOfWork;
