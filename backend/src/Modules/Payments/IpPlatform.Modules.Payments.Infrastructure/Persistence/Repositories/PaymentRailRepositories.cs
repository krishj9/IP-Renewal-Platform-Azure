using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;

public sealed class TenantPaymentInstrumentRepository(PaymentsDbContext dbContext)
    : ITenantPaymentInstrumentRepository
{
    public async Task<TenantPaymentInstrument?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.TenantPaymentInstruments
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task AddAsync(TenantPaymentInstrument aggregate, CancellationToken ct = default)
    {
        await dbContext.TenantPaymentInstruments.AddAsync(aggregate, ct);
    }

    public async Task<IReadOnlyList<TenantPaymentInstrument>> ListByTenantAsync(
        Guid tenantId,
        CancellationToken ct = default)
    {
        return await dbContext.TenantPaymentInstruments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.IsDefault)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<TenantPaymentInstrument?> GetDefaultByTypeAsync(
        Guid tenantId,
        PaymentInstrumentType type,
        CancellationToken ct = default)
    {
        return await dbContext.TenantPaymentInstruments
            .Where(x => x.TenantId == tenantId && x.InstrumentType == type && x.VerificationStatus == InstrumentVerificationStatus.VERIFIED)
            .OrderByDescending(x => x.IsDefault)
            .ThenByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
    }
}

public sealed class PaymentInstructionRepository(PaymentsDbContext dbContext)
    : IPaymentInstructionRepository
{
    public async Task<PaymentInstruction?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.PaymentInstructions
            .Include(x => x.Attempts)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task AddAsync(PaymentInstruction aggregate, CancellationToken ct = default)
    {
        await dbContext.PaymentInstructions.AddAsync(aggregate, ct);
    }

    public async Task<IReadOnlyList<PaymentInstruction>> ListByTenantAsync(
        Guid tenantId,
        CancellationToken ct = default)
    {
        return await dbContext.PaymentInstructions
            .AsNoTracking()
            .Include(x => x.Attempts)
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<PaymentInstruction?> GetByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default)
    {
        var key = IdempotencyKey.FromExisting(idempotencyKey);
        var attempt = await dbContext.PaymentRailAttempts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.IdempotencyKey == key, ct);

        if (attempt is null)
        {
            return null;
        }

        return await dbContext.PaymentInstructions
            .IgnoreQueryFilters()
            .Include(x => x.Attempts)
            .FirstOrDefaultAsync(x => x.Id == attempt.PaymentInstructionId && x.TenantId == attempt.TenantId, ct);
    }

    public async Task<PaymentInstruction?> GetByExternalTransactionIdAsync(
        string externalTransactionId,
        CancellationToken ct = default)
    {
        return await dbContext.PaymentInstructions
            .IgnoreQueryFilters()
            .Include(x => x.Attempts)
            .FirstOrDefaultAsync(x => x.ExternalTransactionId == externalTransactionId, ct);
    }
}

public sealed class InboundWebhookInboxStore(PaymentsDbContext dbContext) : IInboundWebhookInboxStore
{
    public async Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken ct = default)
    {
        return await dbContext.InboundWebhookEvents
            .AsNoTracking()
            .AnyAsync(x => x.Provider == provider && x.ProviderEventId == providerEventId, ct);
    }

    public async Task StageAsync(
        string provider,
        string providerEventId,
        string eventType,
        string payloadSha256,
        string payloadJson,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct = default)
    {
        var row = new InboundWebhookEvent
        {
            Id = Guid.CreateVersion7(),
            Provider = provider,
            ProviderEventId = providerEventId,
            EventType = eventType,
            PayloadSha256 = payloadSha256,
            PayloadJson = payloadJson,
            ReceivedAtUtc = receivedAtUtc
        };

        await dbContext.InboundWebhookEvents.AddAsync(row, ct);
    }
}
