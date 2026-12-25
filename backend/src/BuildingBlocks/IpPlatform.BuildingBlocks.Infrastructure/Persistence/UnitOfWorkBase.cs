using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.BuildingBlocks.Infrastructure.Persistence;

public abstract class UnitOfWorkBase<TContext>(TContext dbContext) : IUnitOfWork, IOutboxWriter
    where TContext : DbContext
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected TContext DbContext { get; } = dbContext;

    public async Task EnqueueAsync(IIntegrationEvent integrationEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var message = new OutboxMessage
        {
            Id = integrationEvent.EventId == Guid.Empty ? Guid.CreateVersion7() : integrationEvent.EventId,
            TenantId = integrationEvent.TenantId,
            EventType = integrationEvent.GetType().FullName ?? integrationEvent.GetType().Name,
            PayloadJson = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), JsonOptions),
            OccurredAtUtc = integrationEvent.OccurredAtUtc,
            ProcessedAtUtc = null,
            RetryCount = 0
        };

        await DbContext.Set<OutboxMessage>().AddAsync(message, ct);
    }

    public async Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        if (DbContext.Database.CurrentTransaction is not null)
        {
            return await DbContext.SaveChangesAsync(ct);
        }

        await using var transaction = await DbContext.Database.BeginTransactionAsync(ct);
        try
        {
            var affected = await DbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return affected;
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }
}
