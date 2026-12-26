using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.OpsAudit.Application.Queries.ListExceptions;

public sealed record ListExceptionsQuery(string? Status = null) : IRequest<IReadOnlyList<ExceptionTicketSummary>>;

public sealed class ListExceptionsQueryHandler(
    IRequestContext requestContext,
    IExceptionTicketRepository repository)
    : IRequestHandler<ListExceptionsQuery, IReadOnlyList<ExceptionTicketSummary>>
{
    public async Task<IReadOnlyList<ExceptionTicketSummary>> Handle(
        ListExceptionsQuery query,
        CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to list exception tickets.",
                httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.PlatformOps or Roles.CompanyAdmin or Roles.IpManager or Roles.FinanceApprover))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "A tenant-scoped user role is required to view exception tickets.",
                httpStatusCode: 403);
        }

        var tickets = await repository.ListByTenantAsync(tenantId, query.Status, ct);

        return tickets.Select(t => new ExceptionTicketSummary(
            t.Id,
            t.TenantId,
            t.RenewalOrderId,
            t.PtoTransactionId,
            t.Channel,
            t.Category.ToString(),
            t.Priority.ToString(),
            t.DueDate,
            t.Status.ToString(),
            t.Summary,
            t.Detail,
            t.ResolutionAction,
            t.ResolutionNotes,
            t.ResolvedByActorId,
            t.ResolvedAtUtc,
            t.CreatedAtUtc)).ToList();
    }
}
