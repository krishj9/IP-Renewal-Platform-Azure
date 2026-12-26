using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Infrastructure.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Host.Api.Workers;

/// <summary>
/// Relays committed outbox_messages rows from Docketing and Payments schemas onto
/// MassTransit (RabbitMQ locally / Azure Service Bus in AKS) with at-least-once delivery.
/// </summary>
public sealed class OutboxRelayWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxRelayWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlyDictionary<string, Type> EventTypeMap = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        [typeof(DocketEventVerifiedIntegrationEvent).FullName!] = typeof(DocketEventVerifiedIntegrationEvent),
        [typeof(RenewalApprovedIntegrationEvent).FullName!] = typeof(RenewalApprovedIntegrationEvent),
        [typeof(CheckPtoStatusIntegrationEvent).FullName!] = typeof(CheckPtoStatusIntegrationEvent),
        [typeof(RenewalConfirmedIntegrationEvent).FullName!] = typeof(RenewalConfirmedIntegrationEvent),
        [typeof(PaymentExceptionRaisedIntegrationEvent).FullName!] = typeof(PaymentExceptionRaisedIntegrationEvent),
        [typeof(CheckPaymentRailStatusIntegrationEvent).FullName!] = typeof(CheckPaymentRailStatusIntegrationEvent),
        [typeof(InvoiceFundedIntegrationEvent).FullName!] = typeof(InvoiceFundedIntegrationEvent)
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var processedAny = false;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var publishEndpoint = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

                var docketingDb = scope.ServiceProvider.GetRequiredService<DocketingDbContext>();
                processedAny |= await RelayBatchAsync(docketingDb, docketingDb.OutboxMessages, publishEndpoint, stoppingToken);

                var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                processedAny |= await RelayBatchAsync(paymentsDb, paymentsDb.OutboxMessages, publishEndpoint, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Outbox relay iteration encountered an error; will retry.");
            }

            if (!processedAny)
            {
                try
                {
                    await Task.Delay(250, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task<bool> RelayBatchAsync(
        DbContext dbContext,
        DbSet<OutboxMessage> outboxSet,
        IPublishEndpoint publishEndpoint,
        CancellationToken ct)
    {
        var pending = await outboxSet
            .IgnoreQueryFilters()
            .Where(x => x.ProcessedAtUtc == null && x.RetryCount < 10)
            .OrderBy(x => x.OccurredAtUtc)
            .Take(25)
            .ToListAsync(ct);

        if (pending.Count == 0)
        {
            return false;
        }

        foreach (var row in pending)
        {
            try
            {
                if (!EventTypeMap.TryGetValue(row.EventType, out var clrType))
                {
                    row.ProcessedAtUtc = DateTimeOffset.UtcNow;
                    row.Error = $"Skipped unregistered event type '{row.EventType}'.";
                    continue;
                }

                var payload = JsonSerializer.Deserialize(row.PayloadJson, clrType, JsonOptions);
                if (payload is null)
                {
                    row.RetryCount++;
                    row.Error = "Failed to deserialize outbox payload.";
                    continue;
                }

                await publishEndpoint.Publish(payload, clrType, ct);
                row.ProcessedAtUtc = DateTimeOffset.UtcNow;
                row.Error = null;
            }
            catch (Exception ex)
            {
                row.RetryCount++;
                row.Error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                logger.LogWarning(ex, "Failed to relay outbox message {MessageId} ({EventType})", row.Id, row.EventType);
            }
        }

        await dbContext.SaveChangesAsync(ct);
        return true;
    }
}
