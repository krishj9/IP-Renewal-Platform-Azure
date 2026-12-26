using FluentValidation;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Host.Api.Endpoints;
using IpPlatform.Host.Api.HealthChecks;
using IpPlatform.Host.Api.Middleware;
using IpPlatform.Host.Api.Workers;
using IpPlatform.Modules.Docketing.Application;
using IpPlatform.Modules.Docketing.Infrastructure;
using IpPlatform.Modules.Docketing.Infrastructure.Messaging;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence;
using IpPlatform.Modules.OpsAudit.Application;
using IpPlatform.Modules.OpsAudit.Infrastructure;
using IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Application;
using IpPlatform.Modules.Payments.Infrastructure;
using IpPlatform.Modules.Payments.Infrastructure.Messaging;
using IpPlatform.Modules.Payments.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Application;
using IpPlatform.Modules.Tenancy.Infrastructure;
using IpPlatform.Modules.Tenancy.Infrastructure.Messaging;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// Request Context
builder.Services.AddScoped<HttpRequestContext>();
builder.Services.AddScoped<IRequestContext>(sp => sp.GetRequiredService<HttpRequestContext>());
builder.Services.AddScoped<IRequestContextSetter>(sp => sp.GetRequiredService<HttpRequestContext>());

// Modules
builder.Services.AddOpsAuditModule(builder.Configuration);
builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddDocketingModule(builder.Configuration);
builder.Services.AddPaymentsModule(builder.Configuration);

// MediatR & Validators
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(TenancyApplicationMarker).Assembly);
    cfg.RegisterServicesFromAssembly(typeof(DocketingApplicationMarker).Assembly);
    cfg.RegisterServicesFromAssembly(typeof(PaymentsApplicationMarker).Assembly);
    cfg.RegisterServicesFromAssembly(typeof(OpsAuditApplicationMarker).Assembly);
});
builder.Services.AddValidatorsFromAssembly(typeof(TenancyApplicationMarker).Assembly);
builder.Services.AddValidatorsFromAssembly(typeof(DocketingApplicationMarker).Assembly);
builder.Services.AddValidatorsFromAssembly(typeof(PaymentsApplicationMarker).Assembly);

// MassTransit (RabbitMQ locally; Azure Service Bus via config swap in Azure/AKS)
builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter();
    x.AddConsumer<DocketEventVerifiedConsumer>();
    // Explicit queue name matches KEDA ScaledObject in Helm (renewals-dispatch)
    x.AddConsumer<RenewalApprovedConsumer>()
        .Endpoint(e => e.Name = "renewals-dispatch");
    x.AddConsumer<CheckPtoStatusConsumer>();
    x.AddConsumer<CheckPaymentRailStatusConsumer>();
    x.AddConsumer<RenewalConfirmedConsumer>();
    x.AddConsumer<InvoiceFundedConsumer>();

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

// Transactional Outbox Relay Background Worker
builder.Services.AddHostedService<OutboxRelayWorker>();

// OpenAPI document generation (/openapi/v1.json) & Scalar UI (/scalar/v1) in Development
builder.Services.AddOpenApi();

// Readiness Health Checks
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<MassTransitHealthCheck>("rabbitmq", tags: ["ready"])
    .AddCheck<BlobStorageHealthCheck>("blob_storage", tags: ["ready"]);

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
            .WithExposedHeaders(
                RequestContextMiddleware.CorrelationIdHeader,
                "X-Document-Sha256",
                "Content-Disposition");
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

    var docketingDb = scope.ServiceProvider.GetRequiredService<DocketingDbContext>();
    await docketingDb.Database.MigrateAsync();

    var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
    await paymentsDb.Database.MigrateAsync();
}

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseCors("Frontend");
app.UseMiddleware<RequestContextMiddleware>();

app.MapHealthEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}
app.MapTenancyEndpoints();
app.MapDocketingEndpoints();
app.MapPaymentsEndpoints();
app.MapPaymentRailEndpoints();
app.MapDisbursementBatchEndpoints();
app.MapPositivePayEndpoints();
app.MapBai2ReconciliationEndpoints();

app.Run();

public partial class Program;
