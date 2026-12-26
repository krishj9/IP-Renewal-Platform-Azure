using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Infrastructure.Bai2;
using IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;
using IpPlatform.Modules.Payments.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;
using IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;
using IpPlatform.Modules.Payments.Infrastructure.RailAdapters;
using IpPlatform.Modules.Payments.Infrastructure.Security;
using IpPlatform.Modules.Payments.Infrastructure.Sftp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IpPlatform.Modules.Payments.Infrastructure;

public static class PaymentsModuleExtensions
{
    public static IServiceCollection AddPaymentsModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        services.AddScoped<AuditSaveChangesInterceptor>();

        services.AddDbContext<PaymentsDbContext>((sp, options) =>
        {
            var auditInterceptor = sp.GetRequiredService<AuditSaveChangesInterceptor>();
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PaymentsDbContext.Schema))
                .AddInterceptors(auditInterceptor);
        });

        var sftpSection = configuration.GetSection(SftpOptions.SectionName);
        services.Configure<SftpOptions>(options =>
        {
            options.Host = string.IsNullOrWhiteSpace(sftpSection["Host"]) ? "localhost" : sftpSection["Host"]!;
            options.Port = int.TryParse(sftpSection["Port"], out var port) ? port : 2222;
            options.Username = string.IsNullOrWhiteSpace(sftpSection["Username"]) ? "pto_bulk" : sftpSection["Username"]!;
            options.Password = string.IsNullOrWhiteSpace(sftpSection["Password"]) ? "pto_local_pass" : sftpSection["Password"]!;
            options.UploadDirectory = string.IsNullOrWhiteSpace(sftpSection["UploadDirectory"]) ? "/upload" : sftpSection["UploadDirectory"]!;
        });

        services.AddScoped<IRenewalOrderRepository, RenewalOrderRepository>();
        services.AddScoped<IPtoTransactionRepository, PtoTransactionRepository>();
        services.AddScoped<IRenewalInvoiceRepository, RenewalInvoiceRepository>();
        services.AddScoped<ITenantPaymentInstrumentRepository, TenantPaymentInstrumentRepository>();
        services.AddScoped<IPaymentInstructionRepository, PaymentInstructionRepository>();
        services.AddScoped<IInboundWebhookInboxStore, InboundWebhookInboxStore>();
        services.AddScoped<IDisbursementBatchRepository, DisbursementBatchRepository>();
        services.AddScoped<IPositivePayIssueRepository, PositivePayIssueRepository>();
        services.AddScoped<IPositivePayExceptionRepository, PositivePayExceptionRepository>();
        services.AddScoped<IBai2StatementRepository, Bai2StatementRepository>();
        services.AddScoped<ICashReconciliationRepository, CashReconciliationRepository>();
        services.AddScoped<ISuspenseLedgerRepository, SuspenseLedgerRepository>();
        services.AddScoped<IPaymentsUnitOfWork, PaymentsUnitOfWork>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IBai2StatementParser, AnsiBai2StatementParser>();
        services.AddSingleton<IBatchFileGenerator<NachaEntryInstruction>, NachaFileGenerator>();
        services.AddSingleton<IBatchFileGenerator<VirtualCardBatchInstruction>, VirtualCardBatchFileGenerator>();
        services.AddSingleton<IBatchFileGenerator<PositivePayIssueInstruction>, PositivePayIssueFileGenerator>();
        services.AddSingleton<IBatchFileGenerator<PositivePayDecisionInstruction>, PositivePayDecisionFileGenerator>();
        services.AddSingleton<IPgpCryptoService, PgpCryptoService>();
        services.AddSingleton<IBankSftpTransport, SshNetBankSftpTransport>();

        services.AddSingleton<IMockPtoModeStore, InMemoryMockPtoModeStore>();
        services.AddSingleton<MockApiPtoAdapter>();
        services.AddSingleton<MockBulkPtoAdapter>();
        services.AddSingleton<MockAgentPtoAdapter>();
        services.AddSingleton<IPtoGatewayResolver, PtoGatewayResolver>();

        services.Configure<PlatformPgpOptions>(configuration.GetSection(PlatformPgpOptions.SectionName));
        services.Configure<PaymentGatewayOptions>(configuration.GetSection(PaymentGatewayOptions.SectionName));
        var gatewayBaseUrl = configuration["PaymentGateway:BaseUrl"] ?? "http://localhost:8090";
        var gatewayTimeoutSeconds = configuration.GetValue("PaymentGateway:TimeoutSeconds", 10);

        services.AddHttpClient<HttpCardPaymentRailAdapter>(client =>
        {
            client.BaseAddress = new Uri(gatewayBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(2, gatewayTimeoutSeconds));
        });
        services.AddHttpClient<HttpAchApiRailAdapter>(client =>
        {
            client.BaseAddress = new Uri(gatewayBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(2, gatewayTimeoutSeconds));
        });

        services.AddSingleton<IMockRailModeStore, InMemoryMockRailModeStore>();
        services.AddSingleton<MockCardPaymentRailAdapter>();
        services.AddSingleton<MockAchApiRailAdapter>();
        services.AddScoped<IPaymentRailResolver, PaymentRailResolver>();
        services.AddSingleton<IWebhookSignatureVerifier, HmacSha256WebhookVerifier>();

        return services;
    }
}
