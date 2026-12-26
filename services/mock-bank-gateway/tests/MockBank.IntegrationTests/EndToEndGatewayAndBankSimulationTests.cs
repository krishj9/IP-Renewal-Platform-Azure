using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Infrastructure.RailAdapters;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MockBank.Application.Dtos;
using MockBank.Infrastructure.Security;
using MockBank.Infrastructure.Webhooks;
using Testcontainers.Azurite;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace MockBank.IntegrationTests;

public sealed class DualHostTestFixture : IAsyncLifetime
{
    public const string WebhookSecret = "e2e-test-hmac-secret-v1";
    private const string SftpUser = "pto_bulk";
    private const string SftpPass = "pto_local_pass";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("ip_platform_e2e")
        .WithUsername("ip_user")
        .WithPassword("ip_e2e_pass")
        .Build();

    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3-management-alpine")
        .WithUsername("guest")
        .WithPassword("guest")
        .Build();

    private readonly AzuriteContainer _azurite = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
        .Build();

    private readonly IContainer _sftp = new ContainerBuilder("atmoz/sftp:latest")
        .WithPortBinding(22, assignRandomHostPort: true)
        .WithCommand($"{SftpUser}:{SftpPass}:1001:1001:upload")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(22))
        .Build();

    public string PlatformPrivatePgp { get; private set; } = string.Empty;
    public string PlatformPublicPgp { get; private set; } = string.Empty;
    public string BankPrivatePgp { get; private set; } = string.Empty;
    public string BankPublicPgp { get; private set; } = string.Empty;

    public string PostgresConnectionString => _postgres.GetConnectionString();
    public string RabbitMqHost => _rabbitMq.Hostname;
    public ushort RabbitMqPort => _rabbitMq.GetMappedPublicPort(5672);
    public string AzuriteConnectionString => _azurite.GetConnectionString();
    public string SftpHost => _sftp.Hostname;
    public int SftpPort => _sftp.GetMappedPublicPort(22);

    public async Task InitializeAsync()
    {
        (PlatformPrivatePgp, PlatformPublicPgp) = BankPgpService.ExportArmoredRsaKeyPair("platform@e2e.local");
        (BankPrivatePgp, BankPublicPgp) = BankPgpService.ExportArmoredRsaKeyPair("bank@e2e.local");

        await Task.WhenAll(
            _postgres.StartAsync(),
            _rabbitMq.StartAsync(),
            _azurite.StartAsync(),
            _sftp.StartAsync());
    }

    public async Task DisposeAsync()
    {
        await Task.WhenAll(
            _postgres.DisposeAsync().AsTask(),
            _rabbitMq.DisposeAsync().AsTask(),
            _azurite.DisposeAsync().AsTask(),
            _sftp.DisposeAsync().AsTask());
    }

    public (WebApplicationFactory<IpPlatform.Host.Api.Middleware.HttpRequestContext> PlatformFactory, WebApplicationFactory<MockBankProgram> BankFactory) CreateLinkedHosts()
    {
        // Mutual lazy HttpMessageHandler bridge between the two ASP.NET Core TestServers
        // so real HTTP calls (Card/ACH APIs AND HMAC-SHA256 webhooks) execute end-to-end with zero sockets needed.
        var platformHandlerRef = new DeferredHandler();
        var bankHandlerRef = new DeferredHandler();

        var bankFactory = new WebApplicationFactory<MockBankProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "Postgres",
                    ["Database:EnsureCreatedOnStartup"] = "true",
                    ["ConnectionStrings:DefaultConnection"] = PostgresConnectionString,
                    ["Sftp:Host"] = SftpHost,
                    ["Sftp:Port"] = SftpPort.ToString(),
                    ["Sftp:Username"] = SftpUser,
                    ["Sftp:Password"] = SftpPass,
                    ["Sftp:RootDirectory"] = "/upload",
                    ["Sftp:PollingEnabled"] = "false",
                    ["Workers:EnableBackgroundWorkers"] = "false",
                    ["Webhook:PlatformBaseUrl"] = "http://platform.local",
                    ["Webhook:SigningSecret"] = WebhookSecret,
                    ["Webhook:DeliveryEnabled"] = "true",
                    ["Pgp:BankPrivateKeyArmored"] = BankPrivatePgp,
                    ["Pgp:PlatformPublicKeyArmored"] = PlatformPublicPgp,
                    ["Pgp:SandboxDevSeed"] = ""
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddHttpClient<MockBank.Application.Ports.IPlatformWebhookClient, HmacPlatformWebhookClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => platformHandlerRef);
            });
        });

        var platformFactory = new WebApplicationFactory<IpPlatform.Host.Api.Middleware.HttpRequestContext>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = PostgresConnectionString,
                    ["RabbitMq:Host"] = RabbitMqHost,
                    ["RabbitMq:Port"] = RabbitMqPort.ToString(),
                    ["RabbitMq:Username"] = "guest",
                    ["RabbitMq:Password"] = "guest",
                    ["AzureBlob:ConnectionString"] = AzuriteConnectionString,
                    ["AzureBlob:ContainerName"] = "ip-documents",
                    ["AzureBlob:CreateContainerIfNotExists"] = "true",
                    ["Sftp:Host"] = SftpHost,
                    ["Sftp:Port"] = SftpPort.ToString(),
                    ["Sftp:Username"] = SftpUser,
                    ["Sftp:Password"] = SftpPass,
                    ["Sftp:UploadDirectory"] = "/upload",
                    ["Database:ApplyMigrationsOnStartup"] = "true",
                    ["PaymentGateway:Mode"] = "Http",
                    ["PaymentGateway:BaseUrl"] = "http://mockbank.local",
                    ["PaymentWebhooks:DefaultSecret"] = WebhookSecret,
                    ["Pgp:PlatformPrivateKeyArmored"] = PlatformPrivatePgp,
                    ["Pgp:BankPublicKeyArmored"] = BankPublicPgp,
                    ["Pgp:SandboxDevSeed"] = ""
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddHttpClient<HttpCardPaymentRailAdapter>(c => c.BaseAddress = new Uri("http://mockbank.local"))
                    .ConfigurePrimaryHttpMessageHandler(() => bankHandlerRef);
                services.AddHttpClient<HttpAchApiRailAdapter>(c => c.BaseAddress = new Uri("http://mockbank.local"))
                    .ConfigurePrimaryHttpMessageHandler(() => bankHandlerRef);
            });
        });

        // Materialize both servers and link their in-memory HTTP handlers.
        _ = bankFactory.Server;
        _ = platformFactory.Server;
        bankHandlerRef.Inner = bankFactory.Server.CreateHandler();
        platformHandlerRef.Inner = platformFactory.Server.CreateHandler();

        return (platformFactory, bankFactory);
    }

    private sealed class DeferredHandler : HttpMessageHandler
    {
        public HttpMessageHandler? Inner { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Inner is null)
            {
                throw new InvalidOperationException("Target TestServer handler has not been initialized.");
            }

            var invoker = new HttpMessageInvoker(Inner, disposeHandler: false);
            return invoker.SendAsync(request, cancellationToken);
        }
    }
}

[CollectionDefinition("DualHost")]
public sealed class DualHostCollection : ICollectionFixture<DualHostTestFixture>;

[Collection("DualHost")]
public sealed class EndToEndGatewayAndBankSimulationTests(DualHostTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task EndToEnd_CreditCardApi_TimeoutRecovery_CaptureWebhook_AndDecline()
    {
        var (platformFactory, bankFactory) = fixture.CreateLinkedHosts();
        await using var _p = platformFactory;
        await using var _b = bankFactory;
        using var platform = platformFactory.CreateClient();
        using var bank = bankFactory.CreateClient();

        await bank.PostAsync("/mock-gw/admin/reset", null);

        // 1. Onboard tenant -> creates $500.00 SOFTWARE invoice
        var onboard = await OnboardTenantAsync(platform, $"CardE2E {Guid.NewGuid():N}");
        var tenantId = onboard.TenantId;
        var invoiceId = onboard.InitialInvoice.InvoiceId;

        // 2. Tokenize mock card via MockBank POST /mock-gw/v1/tokens
        var tokResp = await bank.PostAsJsonAsync("/mock-gw/v1/tokens", new
        {
            instrumentType = "CARD",
            cardNumber = "4242 4242 4242 4242",
            brandOrBank = "VISA",
            expMonth = 12,
            expYear = 2029
        });
        Assert.Equal(HttpStatusCode.Created, tokResp.StatusCode);
        var tokenDto = await tokResp.Content.ReadFromJsonAsync<VaultTokenDto>(JsonOptions);
        Assert.StartsWith("pm_cc_", tokenDto!.Token);

        // 3. Register tokenized card on IP Platform
        var instResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payment-instruments", tenantId, "fin-1", Roles.FinanceApprover, new
        {
            instrumentType = "CARD",
            externalToken = tokenDto.Token,
            brandOrBank = tokenDto.BrandOrBank,
            last4 = tokenDto.Last4,
            expMonth = 12,
            expYear = 2029,
            instantVerified = true,
            isDefault = true
        });
        Assert.Equal(HttpStatusCode.Created, instResp.StatusCode);
        var instrument = await instResp.Content.ReadFromJsonAsync<PaymentInstrumentDto>(JsonOptions);

        // 4. Golden Rule #3: Set CARD mode = TIMEOUT -> Platform enters AWAITING_GATEWAY_CONFIRMATION
        //    and MassTransit CheckPaymentRailStatusConsumer queries GET /mock-gw/v1/charges?idempotency_key=... -> recovers AUTHORIZED!
        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "CARD", mode = "TIMEOUT" });

        var createPiResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover, new
        {
            rail = "CREDIT_CARD_API",
            instrumentId = instrument!.Id,
            invoiceId,
            invoiceKind = "SOFTWARE",
            amountMinorUnits = 50_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });
        Assert.Equal(HttpStatusCode.Created, createPiResp.StatusCode);
        var pi = await createPiResp.Content.ReadFromJsonAsync<PaymentInstructionDto>(JsonOptions);
        Assert.Equal("AWAITING_GATEWAY_CONFIRMATION", pi!.Status);

        var recovered = await PollUntilAsync(
            async () =>
            {
                var list = await GetJsonAsync<List<PaymentInstructionDto>>(platform, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover);
                return list.Single(x => x.Id == pi.Id);
            },
            x => x.Status == "AUTHORIZED");
        Assert.Equal("AUTHORIZED", recovered.Status);

        // 5. Switch back to SUCCESS, capture charge, dispatch HMAC-SHA256 signed `payment.settled` webhook -> SOFTWARE invoice PAID!
        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "CARD", mode = "SUCCESS" });
        var capResp = await SendEmptyAsync(platform, HttpMethod.Post, $"/api/v1/payments/instructions/{pi.Id}/capture", tenantId, "fin-1", Roles.FinanceApprover);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);

        var whResp = await bank.PostAsync("/mock-gw/admin/dispatch-webhooks", null);
        Assert.Equal(HttpStatusCode.OK, whResp.StatusCode);

        var paidInvoice = await PollUntilAsync(
            async () =>
            {
                var invs = await GetJsonAsync<List<InvoiceDto>>(platform, "/api/v1/invoices?type=SOFTWARE", tenantId, "fin-1", Roles.FinanceApprover);
                return invs.Single(i => i.InvoiceId == invoiceId);
            },
            i => i.Status == "PAID");
        Assert.Equal("PAID", paidInvoice.Status);

        // 6. Test CARD_DECLINED -> 402 from MockBank -> Platform marks DECLINED and opens exception ticket
        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "CARD", mode = "CARD_DECLINED" });
        var decResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover, new
        {
            rail = "CREDIT_CARD_API",
            instrumentId = instrument.Id,
            invoiceId,
            invoiceKind = "SOFTWARE",
            amountMinorUnits = 25_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });
        Assert.Equal(HttpStatusCode.Created, decResp.StatusCode);
        var declinedPi = await decResp.Content.ReadFromJsonAsync<PaymentInstructionDto>(JsonOptions);
        Assert.Equal("DECLINED", declinedPi!.Status);
    }

    [Fact]
    public async Task EndToEnd_AchR01Webhook_NachaSftpPartialFail_PositivePay_AndBai2ThreeWayReconciliation()
    {
        var (platformFactory, bankFactory) = fixture.CreateLinkedHosts();
        await using var _p = platformFactory;
        await using var _b = bankFactory;
        using var platform = platformFactory.CreateClient();
        using var bank = bankFactory.CreateClient();

        await bank.PostAsync("/mock-gw/admin/reset", null);
        var onboard = await OnboardTenantAsync(platform, $"TreasuryE2E {Guid.NewGuid():N}");
        var tenantId = onboard.TenantId;

        // === A. ACH REST API + ACH_R01_NSF Signed `ach.returned` Webhook ===
        var verifyResp = await bank.PostAsJsonAsync("/mock-gw/v1/ach/accounts/verify", new
        {
            bankName = "Mock Commercial Bank",
            last4 = "6789",
            routingNumber9Digits = "021000021",
            instantVerified = true
        });
        var bankTok = await verifyResp.Content.ReadFromJsonAsync<VerifyBankAccountResponse>(JsonOptions);

        var achInstResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payment-instruments", tenantId, "fin-1", Roles.FinanceApprover, new
        {
            instrumentType = "BANK_ACH",
            externalToken = bankTok!.Token,
            brandOrBank = "Mock Commercial Bank",
            last4 = "6789",
            routingNumber9Digits = "021000021",
            instantVerified = true,
            isDefault = true
        });
        var achInst = await achInstResp.Content.ReadFromJsonAsync<PaymentInstrumentDto>(JsonOptions);

        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "ACH", mode = "ACH_R01_NSF" });
        var achPiResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover, new
        {
            rail = "ACH_API",
            instrumentId = achInst!.Id,
            invoiceId = onboard.InitialInvoice.InvoiceId,
            invoiceKind = "SOFTWARE",
            secCode = "CCD",
            amountMinorUnits = 50_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION"
        });
        Assert.Equal(HttpStatusCode.Created, achPiResp.StatusCode);
        var achPi = await achPiResp.Content.ReadFromJsonAsync<PaymentInstructionDto>(JsonOptions);
        Assert.Equal("ACCEPTED_BY_ODFI", achPi!.Status);

        var settleResp = await bank.PostAsJsonAsync("/mock-gw/admin/trigger-settlement", new { deliverWebhooksImmediately = true });
        var settleResult = await settleResp.Content.ReadFromJsonAsync<TriggerSettlementResult>(JsonOptions);
        Assert.Equal(1, settleResult!.ReturnedCount);
        Assert.Equal(1, settleResult.WebhooksDispatched);

        var returnedList = await GetJsonAsync<List<PaymentInstructionDto>>(platform, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover);
        var returnedPi = returnedList.Single(x => x.Id == achPi.Id);
        Assert.Equal("RETURNED", returnedPi.Status);
        Assert.Equal("R01", returnedPi.ReturnOrDeclineCode);

        // === B. SFTP PGP NACHA Batch + PARTIAL_BATCH_FAIL (Item 1 SETTLED, Item 2 Isolated R02 Return) ===
        var usOrder1 = await CreateApprovedUsOrderAsync(platform, tenantId, 1);
        var usOrder2 = await CreateApprovedUsOrderAsync(platform, tenantId, 2);

        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "SFTP_NACHA", mode = "PARTIAL_BATCH_FAIL" });

        var dispatchNacha = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payments/batches/nacha/dispatch", tenantId, "ops-1", Roles.PlatformOps, new
        {
            secCode = "CCD",
            renewalOrderIds = new[] { usOrder1.Id, usOrder2.Id }
        });
        Assert.Equal(HttpStatusCode.Created, dispatchNacha.StatusCode);
        var nachaBatch = await dispatchNacha.Content.ReadFromJsonAsync<DisbursementBatchDto>(JsonOptions);

        // Bank polls SFTP, validates PGP + SHA256 + 94-byte NACHA, drops .ack + 799R02 for item 2
        var bankPoll1 = await (await bank.PostAsync("/mock-gw/admin/poll-sftp-now", null)).Content.ReadFromJsonAsync<SftpPollSummary>(JsonOptions);
        Assert.Equal(1, bankPoll1!.NachaBatchesProcessed);

        // Platform ingests bank .ack and 799R02 return files over SFTP
        var ingestResp = await SendEmptyAsync(platform, HttpMethod.Post, "/api/v1/payments/batches/ingest-inbound", tenantId, "ops-1", Roles.PlatformOps);
        Assert.Equal(HttpStatusCode.OK, ingestResp.StatusCode);

        var batches = await GetJsonAsync<List<DisbursementBatchDto>>(platform, "/api/v1/payments/batches", tenantId, "ops-1", Roles.PlatformOps);
        var updatedBatch = batches.Single(b => b.Id == nachaBatch!.Id);
        Assert.Equal("PARTIALLY_SETTLED", updatedBatch.Status);
        Assert.Contains(updatedBatch.Items, i => i.Status == "SETTLED");
        Assert.Contains(updatedBatch.Items, i => i.Status == "RETURNED" && i.ReturnCode == "R02");

        // === C. Positive Pay End-to-End (.ppay.pgp -> Exception Drop -> Ops PAY Decision .dec.pgp) ===
        var ppTransmit = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/payments/positive-pay/issues/transmit", tenantId, "ops-1", Roles.PlatformOps, new
        {
            items = new[]
            {
                new
                {
                    renewalOrderId = usOrder1.Id,
                    instrumentKind = "CHECK",
                    bankAccountMasked = "****7766",
                    serialOrCompanyId = "CHK-90001",
                    action = "ADD",
                    issueDate = "2026-12-26",
                    authorizedAmountMinorUnits = 175_000L,
                    currency = "USD",
                    payeeOrOriginatorName = "USPTO Treasury"
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, ppTransmit.StatusCode);

        var bankPollPp1 = await (await bank.PostAsync("/mock-gw/admin/poll-sftp-now", null)).Content.ReadFromJsonAsync<SftpPollSummary>(JsonOptions);
        Assert.Equal(1, bankPollPp1!.PositivePayIssueFilesProcessed);

        var ppExcTrigger = await bank.PostAsJsonAsync("/mock-gw/admin/trigger-positive-pay-exception", new
        {
            serialOrCompanyId = "CHK-90001",
            instrumentKind = "CHECK",
            presentedPayeeName = "Unexpected Payee LLC",
            presentedAmountMinorUnits = 175_500L,
            mismatchReason = "PAYEE_AND_AMOUNT_MISMATCH",
            cutoffMinutesFromNow = 120
        });
        Assert.Equal(HttpStatusCode.Created, ppExcTrigger.StatusCode);

        var ppIngestResp = await SendEmptyAsync(platform, HttpMethod.Post, "/api/v1/ops/positive-pay/exceptions/ingest", tenantId, "ops-1", Roles.PlatformOps);
        var ppExceptions = await ppIngestResp.Content.ReadFromJsonAsync<List<PositivePayExceptionDto>>(JsonOptions);
        var ppExc = Assert.Single(ppExceptions!);

        // Dual-control PAY decision by distinct actor (fin-approver-2 != ops-1)
        var ppDecideResp = await SendJsonAsync(platform, HttpMethod.Post, $"/api/v1/ops/positive-pay/exceptions/{ppExc.Id}/decide", tenantId, "fin-approver-2", Roles.FinanceApprover, new
        {
            decision = "PAY",
            notes = "Verified legitimate USPTO payee alias."
        });
        Assert.Equal(HttpStatusCode.OK, ppDecideResp.StatusCode);

        var bankPollPp2 = await (await bank.PostAsync("/mock-gw/admin/poll-sftp-now", null)).Content.ReadFromJsonAsync<SftpPollSummary>(JsonOptions);
        Assert.Equal(1, bankPollPp2!.PositivePayDecisionFilesProcessed);

        // === D. BAI2 Statement Generation + 3-Way Cash Reconciliation (with FEE_VARIANCE + $15 Suspense) ===
        // Confirm usOrder1 via BULK_CSV / manual receipt so it reaches RECEIPT_VERIFIED_AWAITING_BAI2
        // and link our BAI2 statement to the settled NACHA item for usOrder1 (+ $10 correspondent fee <= $25 tolerance).
        var epOrder = await CreateConfirmedEpOrderAsync(platform, tenantId);
        Assert.Equal("RECEIPT_VERIFIED_AWAITING_BAI2", epOrder.CashReconciliationStatus);

        // Record a settled ACH disbursement for epOrder's exact IdempotencyKey so MockBank includes it in BAI2
        var epIdemKey = epOrder.Transactions.First().IdempotencyKey;
        await bank.PostAsJsonAsync("/mock-gw/admin/mode", new { scope = "ACH", mode = "SUCCESS" });
        using var bankAchReq = new HttpRequestMessage(HttpMethod.Post, "/mock-gw/v1/ach/transfers")
        {
            Content = JsonContent.Create(new
            {
                tenantId,
                bankAccountToken = bankTok.Token,
                direction = "CREDIT",
                secCode = "CCD",
                amountMinorUnits = epOrder.QuotedPtoFeeMinorUnits,
                currency = "USD",
                remittanceReference = epIdemKey
            })
        };
        bankAchReq.Headers.Add("Idempotency-Key", epIdemKey);
        var directAchResp = await bank.SendAsync(bankAchReq);
        Assert.Equal(HttpStatusCode.Accepted, directAchResp.StatusCode);

        await bank.PostAsJsonAsync("/mock-gw/admin/trigger-settlement", new { deliverWebhooksImmediately = false });

        // Generate PGP-encrypted ANSI X9.43 BAI2 statement with +$10.00 (1,000) fee variance on epOrder + $15.00 (1,500) 699 fee
        var bai2GenResp = await bank.PostAsJsonAsync("/mock-gw/admin/generate-bai2", new
        {
            unmatchedBankFeeMinorUnits = 1_500L,
            feeVarianceCustomerRef = epIdemKey,
            feeVarianceDeltaMinorUnits = 1_000L,
            dropToSftp = true
        });
        Assert.Equal(HttpStatusCode.OK, bai2GenResp.StatusCode);
        var bai2Gen = await bai2GenResp.Content.ReadFromJsonAsync<GenerateBai2Result>(JsonOptions);
        Assert.True(bai2Gen!.DroppedToSftp);
        Assert.True(bai2Gen.TransactionCount >= 3); // NACHA settled item + Positive Pay PAY + epOrder ACH + 699 fee

        // Platform polls /upload/inbound/bai2, decrypts PGP, verifies control totals, runs 3-way reconciliation!
        var bai2IngestResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/ops/reconciliation/bai2/ingest", tenantId, "ops-1", Roles.PlatformOps, new
        {
            pollSftp = true
        });
        Assert.Equal(HttpStatusCode.OK, bai2IngestResp.StatusCode);
        var bai2Ingest = await bai2IngestResp.Content.ReadFromJsonAsync<Bai2IngestResultDto>(JsonOptions);
        Assert.Equal(1, bai2Ingest!.FilesProcessed);
        Assert.True(bai2Ingest.OrdersUpgradedToCashReconciled >= 1);
        Assert.True(bai2Ingest.VarianceJournalEntriesBooked >= 1);
        Assert.True(bai2Ingest.SuspenseEntriesOpened >= 1);

        var finalRenewals = await GetJsonAsync<List<RenewalOrderDto>>(platform, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
        Assert.Equal("CASH_RECONCILED", finalRenewals.Single(r => r.Id == epOrder.Id).CashReconciliationStatus);
    }

    // --- Test Helpers ---

    private static async Task<OnboardTenantResultDto> OnboardTenantAsync(HttpClient platform, string legalName)
    {
        var resp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/tenants", null, "sys-e2e", Roles.System, new
        {
            legalName,
            adminFullName = "Ada Lovelace",
            billingEmail = $"billing-{Guid.NewGuid():N}@e2e.local",
            countryCode = "US",
            paymentMethodBrand = "VISA",
            paymentMethodLast4 = "4242",
            paymentMethodToken = "tok_init_e2e"
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>(JsonOptions))!;
    }

    private static async Task<RenewalOrderDto> CreateApprovedUsOrderAsync(HttpClient platform, Guid tenantId, int idx)
    {
        var assetResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType = "PATENT",
            jurisdictionCode = "US",
            title = $"E2E US Patent #{idx}",
            officialNumber = $"US-{idx:0000}-{Guid.NewGuid():N}"[..16],
            filingDate = "2020-01-15",
            grantDate = "2023-06-01"
        });
        assetResp.EnsureSuccessStatusCode();
        var created = (await assetResp.Content.ReadFromJsonAsync<CreateAssetResultDto>(JsonOptions))!;
        var docket = created.Asset.DocketEvents.First();

        (await SendEmptyAsync(platform, HttpMethod.Post, $"/api/v1/docket-events/{docket.Id}/verify", tenantId, "ip-1", Roles.IpManager)).EnsureSuccessStatusCode();

        var order = await PollUntilAsync(
            async () =>
            {
                var list = await GetJsonAsync<List<RenewalOrderDto>>(platform, "/api/v1/renewals", tenantId, "ip-1", Roles.IpManager);
                return list.FirstOrDefault(r => r.DocketEventId == docket.Id);
            },
            o => o is not null);

        (await SendJsonAsync(platform, HttpMethod.Post, $"/api/v1/renewals/{order!.Id}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision = "PAY" })).EnsureSuccessStatusCode();
        (await SendEmptyAsync(platform, HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantId, "fin-1", Roles.FinanceApprover)).EnsureSuccessStatusCode();

        return (await PollUntilAsync(
            async () =>
            {
                var list = await GetJsonAsync<List<RenewalOrderDto>>(platform, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
                return list.Single(r => r.Id == order.Id);
            },
            o => o.Status == "APPROVED"))!;
    }

    private static async Task<RenewalOrderDto> CreateConfirmedEpOrderAsync(HttpClient platform, Guid tenantId)
    {
        (await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/mocks/pto/API_REST/mode", tenantId, "ops-1", Roles.PlatformOps, new { mode = "SUCCESS" })).EnsureSuccessStatusCode();

        var assetResp = await SendJsonAsync(platform, HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType = "PATENT",
            jurisdictionCode = "EP",
            title = "E2E EP Patent",
            officialNumber = $"EP-{Guid.NewGuid():N}"[..16],
            filingDate = "2022-03-10",
            grantDate = "2024-06-01"
        });
        assetResp.EnsureSuccessStatusCode();
        var created = (await assetResp.Content.ReadFromJsonAsync<CreateAssetResultDto>(JsonOptions))!;
        var docket = created.Asset.DocketEvents.First();

        (await SendEmptyAsync(platform, HttpMethod.Post, $"/api/v1/docket-events/{docket.Id}/verify", tenantId, "ip-1", Roles.IpManager)).EnsureSuccessStatusCode();

        var order = await PollUntilAsync(
            async () =>
            {
                var list = await GetJsonAsync<List<RenewalOrderDto>>(platform, "/api/v1/renewals", tenantId, "ip-1", Roles.IpManager);
                return list.FirstOrDefault(r => r.DocketEventId == docket.Id);
            },
            o => o is not null);

        (await SendJsonAsync(platform, HttpMethod.Post, $"/api/v1/renewals/{order!.Id}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision = "PAY" })).EnsureSuccessStatusCode();
        (await SendEmptyAsync(platform, HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantId, "fin-1", Roles.FinanceApprover)).EnsureSuccessStatusCode();

        return (await PollUntilAsync(
            async () =>
            {
                var list = await GetJsonAsync<List<RenewalOrderDto>>(platform, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
                return list.Single(r => r.Id == order.Id);
            },
            o => o.Status == "CONFIRMED_PAID"))!;
    }

    private static Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client, HttpMethod method, string path, Guid? tenantId, string actorId, string role, object body)
    {
        var req = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        if (tenantId.HasValue) req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> SendEmptyAsync(
        HttpClient client, HttpMethod method, string path, Guid? tenantId, string actorId, string role)
    {
        var req = new HttpRequestMessage(method, path);
        if (tenantId.HasValue) req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return client.SendAsync(req);
    }

    private static async Task<T> GetJsonAsync<T>(HttpClient client, string path, Guid tenantId, string actorId, string role)
    {
        var resp = await SendEmptyAsync(client, HttpMethod.Get, path, tenantId, actorId, role);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private static async Task<T> PollUntilAsync<T>(Func<Task<T>> query, Func<T, bool> predicate, int timeoutSeconds = 20)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
        T last = default!;
        while (DateTimeOffset.UtcNow < deadline)
        {
            last = await query();
            if (predicate(last))
            {
                return last;
            }

            await Task.Delay(250);
        }

        return last;
    }
}
