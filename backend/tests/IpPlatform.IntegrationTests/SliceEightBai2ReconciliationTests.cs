using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Infrastructure.Bai2;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceEightBai2ReconciliationTests(IntegrationTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void AnsiBai2StatementParser_Parses88Continuations_AndRejectsTamperedControlTotals()
    {
        var parser = new AnsiBai2StatementParser();
        var validBai2 = """
            01,021000021,IPPLATFORMSVC,261229,0600,BAI20261229A,80,1,2/
            02,IPPLATFORMSVC,021000021,1,261228,2359,USD,2/
            03,440099887766,USD,010,50000000,,,015,49872500,/
            88,100,225000,1,,400,352500,3,/
            16,165,225000,0,BKREF900101,key-in:1,CCD TENANT FUNDING/
            88,ORIG CO NAME=ACME ROBOTICS INC/
            16,455,175000,0,BKREF900102,key-out:1,CCD USPTO MAINT FEE/
            88,PAT=US10987654/
            16,495,176000,0,BKREF900103,key-wire:1,INTL WIRE TOKYO AGENT/
            88,CORRESP_BANK_FEE=1000/
            16,699,1500,0,BKREF900104,NONEREF,MONTHLY ANALYSIS CHARGE/
            49,101027500,10/
            98,101027500,1,12/
            99,101027500,1,14/
            """;

        var stmt = parser.ParseAndValidate(Guid.CreateVersion7(), validBai2, new string('c', 64), DateTimeOffset.UtcNow);
        Assert.Equal(4, stmt.Lines.Count);
        Assert.Contains("ORIG CO NAME=ACME ROBOTICS INC", stmt.Lines.First().RemittanceText);

        // Tamper 99 trailer control total -> must fail closed with 422 BAI2_CONTROL_TOTAL_MISMATCH
        var tampered = validBai2.Replace("99,101027500,1,14/", "99,101027599,1,14/");
        var ex = Assert.Throws<DomainException>(() =>
            parser.ParseAndValidate(Guid.CreateVersion7(), tampered, new string('d', 64), DateTimeOffset.UtcNow));
        Assert.Equal("BAI2_CONTROL_TOTAL_MISMATCH", ex.Code);
        Assert.Equal(422, ex.HttpStatusCode);
    }

    [Fact]
    public async Task Bai2SftpIngestion_UpgradesRenewalToCashReconciled_BooksToleranceVariance_RoutesAndResolvesSuspense()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"Bai2Tenant {Guid.NewGuid():N}");
        await SetPtoModeAsync(client, "API_REST", "SUCCESS");

        // Confirm 2 EP renewals through Leg 1 (Approved) + Leg 3 (PTO Receipt PDF) -> RECEIPT_VERIFIED_AWAITING_BAI2
        var orderExact = await CreateConfirmedEpOrderAsync(client, tenantId, 1);
        var orderTol = await CreateConfirmedEpOrderAsync(client, tenantId, 2);
        Assert.Equal("RECEIPT_VERIFIED_AWAITING_BAI2", orderExact.CashReconciliationStatus);
        Assert.Equal("RECEIPT_VERIFIED_AWAITING_BAI2", orderTol.CashReconciliationStatus);

        var exactKey = orderExact.Transactions.First().IdempotencyKey;
        var tolKey = orderTol.Transactions.First().IdempotencyKey;
        var ptoFee = orderExact.QuotedPtoFeeMinorUnits; // 120,000
        var tolBankSettled = ptoFee + 1_000L;          // 121,000 (+1,000 correspondent fee <= 2,500 tolerance)
        var bankFee = 1_500L;                          // Unmatched 699 bank analysis charge

        var totalDebits = ptoFee + tolBankSettled + bankFee; // 242,500
        var opening = 10_000_000L;
        var closing = opening - totalDebits;                 // 9,757,500
        var sum03 = opening + closing + 0L + totalDebits;    // 20,000,000
        var ctrl = sum03 + totalDebits;                      // 20,242,500

        var fileId = $"BAI2{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var bai2 = string.Join('\n',
            $"01,021000021,IPPLATFORMSVC,261229,0600,{fileId},80,1,2/",
            "02,IPPLATFORMSVC,021000021,1,261228,2359,USD,2/",
            $"03,440099887766,USD,010,{opening},,,015,{closing},,,100,0,0,,400,{totalDebits},3,/",
            $"16,455,{ptoFee},0,BKREF01,{exactKey},EP PTO EXACT SETTLEMENT/",
            $"16,495,{tolBankSettled},0,BKREF02,{tolKey},EP WIRE WITH 10 USD BANK FEE/",
            $"16,699,{bankFee},0,BKREF03,NONEREF,MONTHLY ACCOUNT ANALYSIS CHARGE/",
            $"49,{ctrl},5/",
            $"98,{ctrl},1,7/",
            $"99,{ctrl},1,9/");

        // Drop PGP-encrypted BAI2 file into atmoz/sftp:/upload/inbound/bai2 and ingest
        using var dropReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/mocks/bai2/drop-and-ingest",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { rawBai2Content = bai2 });
        var dropResp = await client.SendAsync(dropReq);
        Assert.Equal(HttpStatusCode.OK, dropResp.StatusCode);

        var ingest = await dropResp.Content.ReadFromJsonAsync<Bai2IngestResultDto>(JsonOptions);
        Assert.NotNull(ingest);
        Assert.Equal(1, ingest!.FilesProcessed);
        Assert.Equal(2, ingest.MatchesCreated);
        Assert.Equal(2, ingest.OrdersUpgradedToCashReconciled);
        Assert.Equal(1, ingest.VarianceJournalEntriesBooked);
        Assert.Equal(1, ingest.SuspenseEntriesOpened);

        // Verify both RenewalOrders upgraded from RECEIPT_VERIFIED_AWAITING_BAI2 -> CASH_RECONCILED!
        using var renewalsReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
        var renewals = await (await client.SendAsync(renewalsReq)).Content.ReadFromJsonAsync<List<RenewalOrderDto>>(JsonOptions);
        Assert.Equal("CASH_RECONCILED", Assert.Single(renewals!, r => r.Id == orderExact.Id).CashReconciliationStatus);
        Assert.Equal("CASH_RECONCILED", Assert.Single(renewals!, r => r.Id == orderTol.Id).CashReconciliationStatus);

        // Duplicate BAI2 re-upload must be rejected idempotently (0 filesProcessed, 1 duplicateSkipped)
        using var dupReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/ops/reconciliation/bai2/ingest",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { rawBai2Content = bai2, pollSftp = false });
        var dupRes = await (await client.SendAsync(dupReq)).Content.ReadFromJsonAsync<Bai2IngestResultDto>(JsonOptions);
        Assert.Equal(0, dupRes!.FilesProcessed);
        Assert.Equal(1, dupRes.DuplicateFilesSkipped);

        // Resolve the $15.00 (1,500 minor unit) Suspense Ledger entry as ALLOCATED
        var susp = Assert.Single(ingest.SuspenseEntries);
        Assert.Equal("SUSPENSE_UNEXPLAINED_DEBIT", susp.SuspenseType);
        Assert.Equal(1_500L, susp.AmountMinorUnits);

        using var resolveReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/ops/reconciliation/suspense/{susp.Id}/resolve",
            tenantId,
            "fin-1",
            Roles.FinanceApprover,
            new { resolutionStatus = "ALLOCATED", notes = "Booked to GL 6410 Bank Analysis Fees." });
        var resolveResp = await client.SendAsync(resolveReq);
        Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);
        var resolved = await resolveResp.Content.ReadFromJsonAsync<SuspenseLedgerEntryDto>(JsonOptions);
        Assert.Equal("ALLOCATED", resolved!.Status);

        // Verify summary reflects 0 open suspense items
        using var sumReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/ops/reconciliation/summary", tenantId, "fin-1", Roles.FinanceApprover);
        var summary = await (await client.SendAsync(sumReq)).Content.ReadFromJsonAsync<CashReconciliationSummaryDto>(JsonOptions);
        Assert.Equal(1, summary!.StatementsIngested);
        Assert.Equal(2, summary.TotalMatches);
        Assert.Equal(0, summary.OpenSuspenseCount);
    }

    private static async Task<RenewalOrderDto> CreateConfirmedEpOrderAsync(HttpClient client, Guid tenantId, int idx)
    {
        using var assetReq = CreateJsonRequest(HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType = "PATENT",
            jurisdictionCode = "EP",
            title = $"BAI2 EP Patent #{idx}",
            officialNumber = $"EP-B2-{idx}-{Guid.NewGuid():N}"[..16],
            grantDate = "2025-02-01",
            filingDate = "2022-05-10"
        });
        var created = await (await client.SendAsync(assetReq)).Content.ReadFromJsonAsync<CreateAssetResultDto>(JsonOptions);
        var docketId = created!.Asset.DocketEvents.First().Id;

        using var verifyReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/docket-events/{docketId}/verify", tenantId, "ip-1", Roles.IpManager);
        (await client.SendAsync(verifyReq)).EnsureSuccessStatusCode();

        RenewalOrderDto? order = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline && order is null)
        {
            using var lr = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "ip-1", Roles.IpManager);
            var list = await (await client.SendAsync(lr)).Content.ReadFromJsonAsync<List<RenewalOrderDto>>(JsonOptions);
            order = list?.FirstOrDefault(r => r.DocketEventId == docketId);
            if (order is null) await Task.Delay(200);
        }

        using var instReq = CreateJsonRequest(HttpMethod.Post, $"/api/v1/renewals/{order!.Id}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision = "PAY" });
        (await client.SendAsync(instReq)).EnsureSuccessStatusCode();

        using var appReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantId, "fin-1", Roles.FinanceApprover);
        (await client.SendAsync(appReq)).EnsureSuccessStatusCode();

        RenewalOrderDto? confirmed = null;
        deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline && confirmed is null)
        {
            using var lr = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
            var list = await (await client.SendAsync(lr)).Content.ReadFromJsonAsync<List<RenewalOrderDto>>(JsonOptions);
            var candidate = list?.FirstOrDefault(r => r.Id == order.Id);
            if (candidate?.Status == "CONFIRMED_PAID") confirmed = candidate;
            else await Task.Delay(200);
        }

        Assert.NotNull(confirmed);
        return confirmed!;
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

    private static async Task SetPtoModeAsync(HttpClient client, string channel, string mode)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, $"/api/v1/mocks/pto/{channel}/mode", null, "ops-1", Roles.PlatformOps, new { mode });
        (await client.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private static HttpRequestMessage CreateEmptyRequest(HttpMethod method, string url, Guid? tenantId, string actorId, string role)
    {
        var req = new HttpRequestMessage(method, url);
        if (tenantId.HasValue) req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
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
