using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Host.Api.Middleware;

public sealed class HttpRequestContext : IRequestContext, IRequestContextSetter
{
    public Guid? TenantId { get; private set; }
    public string ActorId { get; private set; } = string.Empty;
    public string Role { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;

    public void Populate(Guid? tenantId, string actorId, string role, string correlationId)
    {
        TenantId = tenantId;
        ActorId = actorId;
        Role = role;
        CorrelationId = correlationId;
    }
}

public sealed class RequestContextMiddleware(RequestDelegate next)
{
    public const string TenantIdHeader = "X-Tenant-Id";
    public const string ActorIdHeader = "X-Actor-Id";
    public const string RoleHeader = "X-Role";
    public const string CorrelationIdHeader = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext httpContext, HttpRequestContext requestContext)
    {
        var correlationId = httpContext.Request.Headers[CorrelationIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = Guid.CreateVersion7().ToString("N");
        }

        httpContext.Response.Headers[CorrelationIdHeader] = correlationId;

        if (!httpContext.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
            httpContext.Request.Path.StartsWithSegments("/api/v1/webhooks", StringComparison.OrdinalIgnoreCase))
        {
            requestContext.Populate(null, "system", Roles.System, correlationId);
            await next(httpContext);
            return;
        }

        Guid? tenantId = null;
        var rawTenantId = httpContext.Request.Headers[TenantIdHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(rawTenantId))
        {
            if (!Guid.TryParse(rawTenantId.Trim(), out var parsedTenantId) || parsedTenantId == Guid.Empty)
            {
                throw new DomainException(
                    "INVALID_TENANT_ID",
                    $"Header '{TenantIdHeader}' must be a valid non-empty UUID.",
                    httpStatusCode: 400);
            }

            tenantId = parsedTenantId;
        }

        var rawActorId = httpContext.Request.Headers[ActorIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawActorId))
        {
            throw new DomainException(
                "MISSING_ACTOR_ID",
                $"Header '{ActorIdHeader}' is required.",
                httpStatusCode: 400);
        }

        var rawRole = httpContext.Request.Headers[RoleHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawRole))
        {
            throw new DomainException(
                "MISSING_ROLE",
                $"Header '{RoleHeader}' is required.",
                httpStatusCode: 400);
        }

        var rawNormalized = rawRole.Trim().ToUpperInvariant();
        if (!Roles.All.Contains(rawNormalized))
        {
            throw new DomainException(
                "INVALID_ROLE",
                $"Header '{RoleHeader}' value '{rawRole}' is not recognized.",
                httpStatusCode: 400);
        }

        var canonicalRole = Roles.Normalize(rawNormalized);
        requestContext.Populate(tenantId, rawActorId.Trim(), canonicalRole, correlationId);
        await next(httpContext);
    }
}
