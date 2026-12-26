using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.BuildingBlocks.Application.Abstractions;

public interface IRepository<TAggregate, in TId>
    where TAggregate : AggregateRoot<TId>
    where TId : notnull
{
    Task<TAggregate?> GetByIdAsync(TId id, Guid tenantId, CancellationToken ct = default);
    Task AddAsync(TAggregate aggregate, CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public interface IRequestContext
{
    Guid? TenantId { get; }
    string ActorId { get; }
    string Role { get; }
    string CorrelationId { get; }
}

public interface IRequestContextSetter
{
    void Populate(Guid? tenantId, string actorId, string role, string correlationId);
}

public interface IIntegrationEvent
{
    Guid EventId { get; }
    Guid TenantId { get; }
    DateTimeOffset OccurredAtUtc { get; }
}

public interface IOutboxWriter
{
    Task EnqueueAsync(IIntegrationEvent integrationEvent, CancellationToken ct = default);
}
