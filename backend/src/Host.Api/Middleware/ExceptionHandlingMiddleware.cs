using IpPlatform.BuildingBlocks.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IpPlatform.Host.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext httpContext)
    {
        try
        {
            await next(httpContext);
        }
        catch (DomainException ex)
        {
            logger.LogWarning(ex, "Domain exception {Code}: {Message}", ex.Code, ex.Message);

            httpContext.Response.StatusCode = ex.HttpStatusCode;
            httpContext.Response.ContentType = "application/problem+json";

            var problem = new ProblemDetails
            {
                Status = ex.HttpStatusCode,
                Title = ex.Code,
                Detail = ex.Message,
                Instance = httpContext.Request.Path
            };
            problem.Extensions["code"] = ex.Code;

            await httpContext.Response.WriteAsJsonAsync(problem);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pgEx)
        {
            logger.LogWarning(pgEx, "Unique constraint violation ({Constraint}) on {Path}", pgEx.ConstraintName, httpContext.Request.Path);

            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            httpContext.Response.ContentType = "application/problem+json";

            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "CONFLICT",
                Detail = "A conflicting record already exists.",
                Instance = httpContext.Request.Path
            };
            problem.Extensions["code"] = "CONFLICT";

            await httpContext.Response.WriteAsJsonAsync(problem);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);

            httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
            httpContext.Response.ContentType = "application/problem+json";

            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "INTERNAL_SERVER_ERROR",
                Detail = "An unexpected error occurred.",
                Instance = httpContext.Request.Path
            };

            await httpContext.Response.WriteAsJsonAsync(problem);
        }
    }
}
