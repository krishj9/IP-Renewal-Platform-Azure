using MockBank.Application.Ports;
using MockBank.Application.Services;

namespace MockBank.Host.Workers;

public sealed class SftpBatchPollingWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    MockBankSftpOptions sftpOptions,
    ILogger<SftpBatchPollingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:EnableBackgroundWorkers", true) || !sftpOptions.PollingEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(2, sftpOptions.PollIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<BankSftpBatchAndTreasuryService>();
                var summary = await processor.PollAndProcessAllAsync(stoppingToken);
                var total = summary.NachaBatchesProcessed +
                            summary.VirtualCardBatchesProcessed +
                            summary.PositivePayIssueFilesProcessed +
                            summary.PositivePayDecisionFilesProcessed;
                if (total > 0)
                {
                    logger.LogInformation("Processed {Count} inbound SFTP bank files: {Notes}", total, string.Join(" | ", summary.Notes));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "SFTP polling cycle failed; retrying after {Interval}s.", interval.TotalSeconds);
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}

public sealed class AsyncSettlementWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<AsyncSettlementWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:EnableBackgroundWorkers", true))
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(2, configuration.GetValue("Workers:SettlementPollIntervalSeconds", 5)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<MockBankGatewayService>();
                var result = await svc.TriggerAchSettlementAsync(
                    new MockBank.Application.Dtos.TriggerSettlementRequest(DeliverWebhooksImmediately: false),
                    onlyDueByClock: true,
                    stoppingToken);
                if (result.SettledCount + result.ReturnedCount > 0)
                {
                    logger.LogInformation("Async ACH settlement cycle settled={Settled} returned={Returned}.", result.SettledCount, result.ReturnedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Async ACH settlement cycle failed.");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}

public sealed class WebhookDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<WebhookDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:EnableBackgroundWorkers", true))
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Workers:WebhookPollIntervalSeconds", 2)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<MockBankGatewayService>();
                var delivered = await svc.DispatchDueWebhooksAsync(stoppingToken);
                if (delivered > 0)
                {
                    logger.LogInformation("Delivered {Count} HMAC-SHA256 webhook(s) to IP Platform.", delivered);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Webhook delivery cycle failed.");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}
