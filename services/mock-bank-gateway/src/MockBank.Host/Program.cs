using MockBank.Application.Ports;
using MockBank.Domain;
using MockBank.Host.Endpoints;
using MockBank.Host.Workers;
using MockBank.Infrastructure;
using MockBank.Infrastructure.Persistence;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMockBankGateway(builder.Configuration);
builder.Services.AddOpenApi();

builder.Services.AddHostedService<SftpBatchPollingWorker>();
builder.Services.AddHostedService<AsyncSettlementWorker>();
builder.Services.AddHostedService<WebhookDeliveryWorker>();

var app = builder.Build();

// Initialize mock_bank schema tables safely (supports both dedicated SQLite and shared Postgres DB).
if (app.Configuration.GetValue("Database:EnsureCreatedOnStartup", true))
{
    await MockBankDbInitializer.EnsureSchemaCreatedAsync(app.Services);
}

// Structured RFC 7807 ProblemDetails exception handling.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (MockBankException ex)
    {
        context.Response.StatusCode = ex.HttpStatusCode;
        await context.Response.WriteAsJsonAsync(new
        {
            type = $"https://mock-bank.local/errors/{ex.Code.ToLowerInvariant()}",
            title = ex.Code,
            status = ex.HttpStatusCode,
            detail = ex.Message
        });
    }
});

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy", service = "mock-bank-gateway" }));

app.MapGet("/health/ready", async (MockBankDbContext db, ISftpFileClient sftp, CancellationToken ct) =>
{
    var dbHealthy = await db.Database.CanConnectAsync(ct);
    var sftpHealthy = await sftp.CheckConnectivityAsync(ct);
    var status = dbHealthy && sftpHealthy ? "Healthy" : "Degraded";
    var statusCode = dbHealthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;

    return Results.Json(new
    {
        status,
        checks = new
        {
            database = new { status = dbHealthy ? "Healthy" : "Unhealthy" },
            sftp = new { status = sftpHealthy ? "Healthy" : "Unhealthy" }
        }
    }, statusCode: statusCode);
});

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Sandbox"))
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.MapGatewayEndpoints();
app.MapAdminControlEndpoints();

app.Run();

public partial class MockBankProgram;
