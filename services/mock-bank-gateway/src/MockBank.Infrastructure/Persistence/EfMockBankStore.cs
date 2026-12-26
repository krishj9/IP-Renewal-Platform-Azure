using Microsoft.EntityFrameworkCore;
using MockBank.Application.Ports;
using MockBank.Domain.Entities;

namespace MockBank.Infrastructure.Persistence;

public sealed class EfMockBankStore(MockBankDbContext db) : IMockBankStore
{
    public Task<VaultToken?> FindTokenAsync(string token, CancellationToken ct = default) =>
        db.VaultTokens.FirstOrDefaultAsync(x => x.Token == token, ct);

    public async Task AddTokenAsync(VaultToken token, CancellationToken ct = default) =>
        await db.VaultTokens.AddAsync(token, ct);

    public Task<GatewayCharge?> FindChargeByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        db.GatewayCharges.FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, ct);

    public Task<GatewayCharge?> FindChargeByExternalIdAsync(string externalChargeId, CancellationToken ct = default) =>
        db.GatewayCharges.FirstOrDefaultAsync(x => x.ExternalChargeId == externalChargeId, ct);

    public async Task AddChargeAsync(GatewayCharge charge, CancellationToken ct = default) =>
        await db.GatewayCharges.AddAsync(charge, ct);

    public async Task<IReadOnlyList<GatewayCharge>> ListUnreportedCapturedChargesAsync(CancellationToken ct = default) =>
        await db.GatewayCharges
            .Where(x => !x.ReportedInBai2 && (x.Status == "CAPTURED" || x.Status == "PARTIALLY_REFUNDED"))
            .OrderBy(x => x.CreatedAtUtc)
            .ToListAsync(ct);

    public Task<AchTransfer?> FindAchByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        db.AchTransfers.FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, ct);

    public Task<AchTransfer?> FindAchByExternalIdAsync(string externalTransferId, CancellationToken ct = default) =>
        db.AchTransfers.FirstOrDefaultAsync(x => x.ExternalTransferId == externalTransferId, ct);

    public async Task AddAchTransferAsync(AchTransfer transfer, CancellationToken ct = default) =>
        await db.AchTransfers.AddAsync(transfer, ct);

    public async Task<IReadOnlyList<AchTransfer>> ListPendingAchTransfersAsync(DateTimeOffset? dueBeforeUtc, CancellationToken ct = default)
    {
        var items = await db.AchTransfers
            .Where(x => x.Status == "ACCEPTED_BY_ODFI")
            .ToListAsync(ct);

        // Filter DateTimeOffset in-memory so both PostgreSQL and SQLite behave identically.
        return items
            .Where(x => !dueBeforeUtc.HasValue || x.EffectiveSettlementAtUtc <= dueBeforeUtc.Value)
            .OrderBy(x => x.CreatedAtUtc)
            .ToList();
    }

    public async Task<IReadOnlyList<AchTransfer>> ListUnreportedSettledAchTransfersAsync(CancellationToken ct = default)
    {
        var items = await db.AchTransfers
            .Where(x => !x.ReportedInBai2 && x.Status == "SETTLED")
            .ToListAsync(ct);
        return items.OrderBy(x => x.CreatedAtUtc).ToList();
    }

    public Task<bool> BatchExistsAsync(string batchNumber, string plaintextSha256, CancellationToken ct = default) =>
        db.InboundBatches.AnyAsync(x => x.BatchNumber == batchNumber && x.PlaintextSha256 == plaintextSha256, ct);

    public async Task AddInboundBatchAsync(InboundBatchRecord batch, CancellationToken ct = default) =>
        await db.InboundBatches.AddAsync(batch, ct);

    public async Task<IReadOnlyList<InboundBatchItem>> ListUnreportedSettledBatchItemsAsync(CancellationToken ct = default) =>
        await db.InboundBatchItems
            .Where(x => !x.ReportedInBai2 && x.Disposition == "SETTLED")
            .ToListAsync(ct);

    public async Task AddPositivePayIssueAsync(PositivePayAuthorizedIssue issue, CancellationToken ct = default) =>
        await db.PositivePayIssues.AddAsync(issue, ct);

    public async Task<PositivePayAuthorizedIssue?> FindPositivePayIssueBySerialAsync(string serialOrCompanyId, CancellationToken ct = default)
    {
        var items = await db.PositivePayIssues
            .Where(x => x.SerialOrCompanyId == serialOrCompanyId)
            .ToListAsync(ct);
        return items.OrderByDescending(x => x.IngestedAtUtc).FirstOrDefault();
    }

    public async Task AddPositivePayExceptionAsync(PositivePaySimulatedException exception, CancellationToken ct = default) =>
        await db.PositivePayExceptions.AddAsync(exception, ct);

    public Task<PositivePaySimulatedException?> FindPositivePayExceptionByBankRefAsync(string bankItemReference, CancellationToken ct = default) =>
        db.PositivePayExceptions.FirstOrDefaultAsync(x => x.BankItemReference == bankItemReference, ct);

    public async Task<IReadOnlyList<PositivePaySimulatedException>> ListUnreportedPaidPositivePayExceptionsAsync(CancellationToken ct = default) =>
        await db.PositivePayExceptions
            .Where(x => !x.ReportedInBai2 && x.Status == "HONORED_PAY")
            .ToListAsync(ct);

    public async Task<Bai2GeneratedStatement?> GetLatestBai2StatementAsync(CancellationToken ct = default)
    {
        var items = await db.Bai2Statements.ToListAsync(ct);
        return items.OrderByDescending(x => x.GeneratedAtUtc).FirstOrDefault();
    }

    public async Task AddBai2StatementAsync(Bai2GeneratedStatement statement, CancellationToken ct = default) =>
        await db.Bai2Statements.AddAsync(statement, ct);

    public async Task AddWebhookDeliveryAsync(OutboundWebhookDelivery delivery, CancellationToken ct = default) =>
        await db.OutboundWebhooks.AddAsync(delivery, ct);

    public async Task<IReadOnlyList<OutboundWebhookDelivery>> ListDueWebhookDeliveriesAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken ct = default)
    {
        var items = await db.OutboundWebhooks
            .Where(x => x.Status == "PENDING")
            .ToListAsync(ct);

        return items
            .Where(x => x.NextAttemptAtUtc <= nowUtc)
            .OrderBy(x => x.CreatedAtUtc)
            .Take(maxCount)
            .ToList();
    }

    public Task<SimulationSetting?> GetSimulationSettingAsync(string scopeKey, CancellationToken ct = default) =>
        db.SimulationSettings.FirstOrDefaultAsync(x => x.ScopeKey == scopeKey, ct);

    public async Task<IReadOnlyList<SimulationSetting>> ListSimulationSettingsAsync(CancellationToken ct = default) =>
        await db.SimulationSettings.OrderBy(x => x.ScopeKey).ToListAsync(ct);

    public async Task UpsertSimulationSettingAsync(SimulationSetting setting, CancellationToken ct = default) =>
        await db.SimulationSettings.AddAsync(setting, ct);

    public async Task<MockBankStateSnapshot> GetStateSnapshotAsync(CancellationToken ct = default)
    {
        return new MockBankStateSnapshot(
            await db.VaultTokens.CountAsync(ct),
            await db.GatewayCharges.CountAsync(ct),
            await db.AchTransfers.CountAsync(ct),
            await db.InboundBatches.CountAsync(ct),
            await db.PositivePayIssues.CountAsync(ct),
            await db.PositivePayExceptions.CountAsync(ct),
            await db.Bai2Statements.CountAsync(ct),
            await db.OutboundWebhooks.CountAsync(x => x.Status == "PENDING", ct),
            await db.OutboundWebhooks.CountAsync(x => x.Status == "DELIVERED", ct),
            await db.SimulationSettings.OrderBy(x => x.ScopeKey).ToListAsync(ct));
    }

    public async Task ResetAllAsync(CancellationToken ct = default)
    {
        db.OutboundWebhooks.RemoveRange(db.OutboundWebhooks);
        db.Bai2Statements.RemoveRange(db.Bai2Statements);
        db.PositivePayExceptions.RemoveRange(db.PositivePayExceptions);
        db.PositivePayIssues.RemoveRange(db.PositivePayIssues);
        db.InboundBatchItems.RemoveRange(db.InboundBatchItems);
        db.InboundBatches.RemoveRange(db.InboundBatches);
        db.AchTransfers.RemoveRange(db.AchTransfers);
        db.GatewayCharges.RemoveRange(db.GatewayCharges);
        db.VaultTokens.RemoveRange(db.VaultTokens);
        db.SimulationSettings.RemoveRange(db.SimulationSettings);
        await db.SaveChangesAsync(ct);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
