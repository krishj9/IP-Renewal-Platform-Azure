using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceSevenPositivePayTests(IntegrationTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task PositivePay_TransmitIssues_IngestExceptions_EnforceDualControlAndCutoffAutoReturn()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"PositivePayTenant {Guid.NewGuid():N}");

        // 1. Transmit PGP Positive Pay issue file (1 Check + 1 ACH Debit Rule)
        using var issueReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/payments/positive-pay/issues/transmit",
            tenantId,
            "fin-creator-1",
            Roles.FinanceApprover,
            new
            {
                items = new object[]
                {
                    new
                    {
                        renewalOrderId = (Guid?)null,
                        instrumentKind = "CHECK",
                        bankAccountMasked = "****7766",
                        serialOrCompanyId = "0000104821",
                        payeeOrOriginatorName = "USPTO DIRECTOR OF PATENTS",
                        authorizedAmountMinorUnits = 175_000L,
                        currency = "USD"
                    },
                    new
                    {
                        renewalOrderId = (Guid?)null,
                        instrumentKind = "ACH_DEBIT_RULE",
                        bankAccountMasked = "****7766",
                        serialOrCompanyId = "1520998877",
                        payeeOrOriginatorName = "USPTO FEE COLLECTION",
                        authorizedAmountMinorUnits = 360_000L,
                        currency = "USD"
                    }
                }
            });
        var issueResp = await client.SendAsync(issueReq);
        Assert.Equal(HttpStatusCode.Created, issueResp.StatusCode);
        var transmit = await issueResp.Content.ReadFromJsonAsync<PositivePayTransmitResultDto>(JsonOptions);
        Assert.NotNull(transmit);
        Assert.Equal(2, transmit!.RecordCount);

        var sftp = factory.Services.GetRequiredService<IBankSftpTransport>();
        Assert.True(await sftp.FileExistsAsync($"outbound/positive-pay/issues/{transmit.BatchFileName}"));

        // 2. Simulate inbound PGP-signed bank exception file:
        //    - Rogue ACH Company ID (cutoff +3h -> will decide RETURN manually)
        //    - Altered Check payee/amount (cutoff +10m -> inside T-15m auto-RETURN window!)
        var rogueRef = $"BK-ROGUE-{Guid.NewGuid():N}"[..18];
        var checkRef = $"BK-CHECK-{Guid.NewGuid():N}"[..18];

        using var simReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/mocks/positive-pay/simulate-exception",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new
            {
                exceptions = new object[]
                {
                    new
                    {
                        bankItemReference = rogueRef,
                        instrumentKind = "ACH_DEBIT_RULE",
                        presentedSerialOrCompanyId = "9999888877",
                        presentedPayeeName = "ROGUE DEBIT CORP",
                        presentedAmountMinorUnits = 395_000L,
                        currency = "USD",
                        mismatchReason = "UNAUTHORIZED_ACH_COMPANY_ID",
                        cutoffAtUtc = DateTimeOffset.UtcNow.AddHours(3)
                    },
                    new
                    {
                        bankItemReference = checkRef,
                        instrumentKind = "CHECK",
                        presentedSerialOrCompanyId = "0000104821",
                        presentedPayeeName = "ALTERED PAYEE LLC",
                        presentedAmountMinorUnits = 195_000L,
                        currency = "USD",
                        mismatchReason = "PAYEE_NAME_MISMATCH",
                        cutoffAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
                    }
                }
            });
        var simResp = await client.SendAsync(simReq);
        Assert.Equal(HttpStatusCode.OK, simResp.StatusCode);
        var ingested = await simResp.Content.ReadFromJsonAsync<List<PositivePayExceptionDto>>(JsonOptions);
        Assert.NotNull(ingested);
        Assert.Equal(2, ingested!.Count);

        var rogueEx = Assert.Single(ingested, e => e.BankItemReference == rogueRef);
        var checkEx = Assert.Single(ingested, e => e.BankItemReference == checkRef);
        Assert.Equal("USPTO DIRECTOR OF PATENTS", checkEx.IssuedPayeeName);
        Assert.Equal(175_000L, checkEx.IssuedAmountMinorUnits);

        // Verify CRITICAL ops.exception_tickets were opened
        using var excListReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/ops/exceptions", tenantId, "ops-1", Roles.PlatformOps);
        var tickets = await (await client.SendAsync(excListReq)).Content.ReadFromJsonAsync<List<ExceptionTicketSummary>>(JsonOptions);
        Assert.Contains(tickets!, t => t.Id == rogueEx.ExceptionTicketId && t.Category == "POSITIVE_PAY_EXCEPTION" && t.Priority == "CRITICAL");

        // 3. PLATFORM_OPS attempting PAY override must be blocked with 403 Forbidden!
        using var opsPayReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/ops/positive-pay/exceptions/{rogueEx.Id}/decide",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { decision = "PAY", notes = "Should be forbidden" });
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(opsPayReq)).StatusCode);

        // 4. PLATFORM_OPS decides RETURN on rogue ACH -> DECIDED_RETURN + PGP decision file uploaded
        using var opsRetReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/ops/positive-pay/exceptions/{rogueEx.Id}/decide",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { decision = "RETURN", notes = "Unauthorized ACH Company ID." });
        var opsRetResp = await client.SendAsync(opsRetReq);
        Assert.Equal(HttpStatusCode.OK, opsRetResp.StatusCode);
        var decidedRogue = await opsRetResp.Content.ReadFromJsonAsync<PositivePayExceptionDto>(JsonOptions);
        Assert.Equal("DECIDED_RETURN", decidedRogue!.Status);

        // 5. Enforce pre-cutoff watchdog -> unactioned check (10m to cutoff <= 15m margin) fails closed to AUTO_RETURNED_AT_CUTOFF!
        using var cutoffReq = CreateEmptyRequest(HttpMethod.Post, "/api/v1/ops/positive-pay/enforce-cutoff", tenantId, "ops-1", Roles.PlatformOps);
        var cutoffResp = await client.SendAsync(cutoffReq);
        Assert.Equal(HttpStatusCode.OK, cutoffResp.StatusCode);
        var enforced = await cutoffResp.Content.ReadFromJsonAsync<PositivePayCutoffEnforcementResultDto>(JsonOptions);
        Assert.NotNull(enforced);
        Assert.Equal(1, enforced!.AutoReturnedCount);
        Assert.NotNull(enforced.DecisionBatchFile);
        Assert.True(await sftp.FileExistsAsync($"outbound/positive-pay/decisions/{enforced.DecisionBatchFile}"));
        Assert.Equal("AUTO_RETURNED_AT_CUTOFF", enforced.AutoReturnedItems[0].Status);
    }

    private static async Task<Guid> OnboardTenantAsync(HttpClient client, string legalName)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, "/api/v1/tenants", null, "system-test", Roles.System, new
        {
            legalName,
            adminFullName = "Jane Admin",
            billingEmail = "billing@example.com",
            countryCode = "US",
            paymentMethodBrand = "VISA",
            paymentMethodLast4 = "4242",
            paymentMethodToken = "tok_test_card_4242"
        });
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>(JsonOptions))!.TenantId;
    }

    private static HttpRequestMessage CreateEmptyRequest(HttpMethod method, string url, Guid? tenantId, string actorId, string role)
    {
        var req = new HttpRequestMessage(method, url);
        if (tenantId.HasValue)
        {
            req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        }

        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return req;
    }

    private static HttpRequestMessage CreateJsonRequest(HttpMethod method, string url, Guid? tenantId, string actorId, string role, object body)
    {
        var req = CreateEmptyRequest(method, url, tenantId, actorId, role);
        req.Content = JsonContent.Create(body);
        return req;
    }
}
