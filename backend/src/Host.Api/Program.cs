using FluentValidation;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Host.Api.Endpoints;
using IpPlatform.Host.Api.HealthChecks;
using IpPlatform.Host.Api.Middleware;
using IpPlatform.Modules.OpsAudit.Infrastructure;
using IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Application;
using IpPlatform.Modules.Tenancy.Infrastructure;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Request Context
builder.Services.AddScoped<HttpRequestContext>();
builder.Services.AddScoped<IRequestContext>(sp => sp.GetRequiredService<HttpRequestContext>());

// Modules
builder.Services.AddOpsAuditModule(builder.Configuration);
builder.Services.AddTenancyModule(builder.Configuration);

// MediatR & Validators
builder.Services.AddMediatR(cfg =>
    cfg.RegisterServicesFromAssembly(typeof(TenancyApplicationMarker).Assembly));
builder.Services.AddValidatorsFromAssembly(typeof(TenancyApplicationMarker).Assembly);

// MassTransit (RabbitMQ locally; Azure Service Bus via config swap in Azure/AKS)
builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter();
    x.UsingRabbitMq((context, cfg) =>
    {
        var host = builder.Configuration["RabbitMq:Host"] ?? "localhost";
        var port = builder.Configuration.GetValue<ushort?>("RabbitMq:Port") ?? 5672;
        var virtualHost = builder.Configuration["RabbitMq:VirtualHost"] ?? "/";
        var username = builder.Configuration["RabbitMq:Username"] ?? "guest";
        var password = builder.Configuration["RabbitMq:Password"] ?? "guest";

        cfg.Host(host, port, virtualHost, h =>
        {
            h.Username(username);
            h.Password(password);
        });

        cfg.ConfigureEndpoints(context);
    });
});

// Readiness Health Checks
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<MassTransitHealthCheck>("rabbitmq", tags: ["ready"]);

// CORS for local Angular 22 dev server
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:4200"];
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders(RequestContextMiddleware.CorrelationIdHeader);
    });
});

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var opsDb = scope.ServiceProvider.GetRequiredService<OpsAuditDbContext>();
    await opsDb.Database.MigrateAsync();

    var tenancyDb = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
    await tenancyDb.Database.MigrateAsync();
}

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseCors("Frontend");
app.UseMiddleware<RequestContextMiddleware>();

app.MapHealthEndpoints();
app.MapTenancyEndpoints();

app.Run();

public partial class Program;
