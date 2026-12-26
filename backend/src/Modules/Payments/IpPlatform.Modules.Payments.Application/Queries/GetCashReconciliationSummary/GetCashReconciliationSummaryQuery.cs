using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.GetCashReconciliationSummary;

public sealed record GetCashReconciliationSummaryQuery : IRequest<CashReconciliationSummaryDto>;

public sealed class GetCashReconciliationSummaryQueryHandler(
    IRequestContext requestContext,
    IBai2StatementRepository statementRepository,
    ICashReconciliationRepository matchRepository,
    ISuspenseLedgerRepository suspenseRepository)
    : IRequestHandler<GetCashReconciliationSummaryQuery, CashReconciliationSummaryDto>
{
    public async Task<CashReconciliationSummaryDto> Handle(GetCashReconciliationSummaryQuery request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var statements = await statementRepository.ListByTenantAsync(tenantId, ct);
        var matches = await matchRepository.ListByTenantAsync(tenantId, ct);
        var suspense = await suspenseRepository.ListByTenantAsync(tenantId, ct);

        var openSuspense = suspense.Where(s => s.Status == SuspenseEntryStatus.OPEN).ToList();
        var openTotal = openSuspense.Aggregate(0L, (acc, s) => checked(acc + s.Amount.AmountMinorUnits));

        return new CashReconciliationSummaryDto(
            statements.Count,
            matches.Count,
            matches.Count(m => m.MatchMode is Bai2LineMatchStatus.MATCHED_EXACT_3WAY or Bai2LineMatchStatus.MATCHED_BATCH_3WAY),
            matches.Count(m => m.MatchMode == Bai2LineMatchStatus.MATCHED_WITH_TOLERANCE_VARIANCE),
            openSuspense.Count,
            openTotal,
            "USD",
            statements.Select(s => s.ToDto()).ToList(),
            matches.Take(20).Select(m => m.ToDto()).ToList());
    }
}
