using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;

namespace IpPlatform.Modules.Payments.Application.Ports;

public sealed record PositivePayIssueInstruction(
    string InstrumentKind,
    string BankAccountMasked,
    string SerialOrCompanyId,
    string Action,
    DateOnly IssueDate,
    Money AuthorizedAmount,
    string PayeeOrOriginatorName,
    string ReferenceKey);

public sealed record PositivePayDecisionInstruction(
    string BankItemReference,
    string InstrumentKind,
    string PresentedSerialOrCompanyId,
    Money PresentedAmount,
    string Decision,
    string DecidedByActorId,
    string Notes);

public interface IPositivePayIssueRepository : IRepository<PositivePayIssueRecord, Guid>
{
    Task<IReadOnlyList<PositivePayIssueRecord>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<PositivePayIssueRecord?> GetBySerialAsync(Guid tenantId, string serialOrCompanyId, CancellationToken ct = default);
}

public interface IPositivePayExceptionRepository : IRepository<PositivePayException, Guid>
{
    Task<IReadOnlyList<PositivePayException>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<bool> ExistsByBankReferenceAsync(Guid tenantId, string bankItemReference, CancellationToken ct = default);
    Task<IReadOnlyList<PositivePayException>> ListPendingPastAutoDefaultAsync(Guid tenantId, DateTimeOffset nowUtc, CancellationToken ct = default);
}
