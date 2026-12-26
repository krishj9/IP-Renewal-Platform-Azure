using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Renci.SshNet;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceThreeIntegrationTests(IntegrationTestFixture fixture)
{
    private static readonly byte[] MinimalPdfBytes = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n% Manual Agent Receipt PDF\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n");

    [Fact]
    public async Task HappyPath_ApiRest_VerifiesQuotesApprovesReconcilesRollsOverAndIssuesSeparatedRenewalInvoice()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantA = await OnboardTenantAsync(client, $"HappyPath EP {Guid.NewGuid():N}");
        var tenantB = await OnboardTenantAsync(client, $"CrossTenant B {Guid.NewGuid():N}");

        await SetMockModeAsync(client, "API_REST", "SUCCESS");

        // Create EP patent -> verify deadline -> Outbox + MassTransit auto-creates ESTIMATED RenewalOrder
        var created = await CreateAssetAsync(client, tenantA, "PATENT", "EP", "2025-02-01", "2022-05-10");
        var initialEvent = Assert.Single(created.Asset.DocketEvents);
        await VerifyDocketEventAsync(client, tenantA, initialEvent.Id);

        var order = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantA)).FirstOrDefault(r => r.DocketEventId == initialEvent.Id),
            o => o is not null);
        Assert.NotNull(order);
        Assert.Equal("ESTIMATED", order!.Status);
        Assert.Equal("API_REST", order.Channel);
        Assert.Equal(120_000L, order.QuotedPtoFeeMinorUnits);
        Assert.Equal(15_000L, order.QuotedServiceFeeMinorUnits);

        // Golden Rule #1: Finance cannot approve before IP Manager instructs PAY
        using var prematureApprove = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantA, "fin-1", Roles.FinanceApprover);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(prematureApprove)).StatusCode);

        // IP Manager instructs PAY
        await InstructRenewalAsync(client, tenantA, order.Id, "PAY");

        // Golden Rule #1: IP Manager cannot approve
        using var ipApprove = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantA, "ip-1", Roles.IpManager);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(ipApprove)).StatusCode);

        // Finance approves -> Outbox -> MassTransit renewals-dispatch -> MockApiPtoAdapter -> ReconcileReceipt -> CONFIRMED_PAID
        await ApproveRenewalAsync(client, tenantA, order.Id);

        var confirmed = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantA)).FirstOrDefault(r => r.Id == order.Id),
            o => o?.Status == "CONFIRMED_PAID");
        Assert.NotNull(confirmed);
        Assert.NotNull(confirmed!.ConfirmedReceiptDocumentId);

        // Receipt PDF downloadable by Tenant A, blocked (404) for Tenant B
        using var dlA = CreateEmptyRequest(HttpMethod.Get, $"/api/v1/documents/{confirmed.ConfirmedReceiptDocumentId}/download", tenantA, "fin-a", Roles.FinanceApprover);
        var dlAResp = await client.SendAsync(dlA);
        Assert.Equal(HttpStatusCode.OK, dlAResp.StatusCode);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await dlAResp.Content.ReadAsByteArrayAsync()));

        using var dlB = CreateEmptyRequest(HttpMethod.Get, $"/api/v1/documents/{confirmed.ConfirmedReceiptDocumentId}/download", tenantB, "fin-b", Roles.FinanceApprover);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(dlB)).StatusCode);

        // Next EP annual DocketEvent automatically rolled over as UNVERIFIED
        var rolledAsset = await PollUntilAsync(
            async () => (await ListAssetsAsync(client, tenantA)).FirstOrDefault(a => a.Id == created.Asset.Id),
            a => a is not null && a.DocketEvents.Count >= 2);
        Assert.NotNull(rolledAsset);
        Assert.Contains(rolledAsset!.DocketEvents, e => e.Id != initialEvent.Id && e.VerificationStatus == "UNVERIFIED");

        // Separated Invoices (BR-08): 1 SOFTWARE ($500) + 1 RENEWAL ($1,200 pass-through + $150 service fee)
        var renewalInvoices = await ListInvoicesAsync(client, tenantA, "RENEWAL");
        var renewalInv = Assert.Single(renewalInvoices);
        Assert.Equal("RENEWAL", renewalInv.InvoiceType);
        Assert.Equal(135_000L, renewalInv.TotalAmountMinorUnits);
        Assert.Contains(renewalInv.LineItems, li => li.Category == "PASS_THROUGH_PTO_FEE" && li.LineTotalMinorUnits == 120_000L);
        Assert.Contains(renewalInv.LineItems, li => li.Category == "PLATFORM_SERVICE_FEE" && li.LineTotalMinorUnits == 15_000L);

        var softwareInvoices = await ListInvoicesAsync(client, tenantA, "SOFTWARE");
        Assert.Single(softwareInvoices);

        // Tenant B sees zero Tenant A renewals or renewal invoices
        Assert.Empty(await ListRenewalsAsync(client, tenantB));
        Assert.Empty(await ListInvoicesAsync(client, tenantB, "RENEWAL"));
    }

    [Fact]
    public async Task ApiRest_TimeoutMode_NeverAutoRetriesAndCreatesOpsTicket()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"Timeout Test {Guid.NewGuid():N}");
        await SetMockModeAsync(client, "API_REST", "TIMEOUT");

        var created = await CreateAssetAsync(client, tenantId, "PATENT", "EP", "2025-02-01", "2022-05-10");
        var ev = Assert.Single(created.Asset.DocketEvents);
        await VerifyDocketEventAsync(client, tenantId, ev.Id);

        var order = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantId)).FirstOrDefault(r => r.DocketEventId == ev.Id),
            o => o is not null);
        Assert.NotNull(order);

        await InstructRenewalAsync(client, tenantId, order!.Id, "PAY");
        await ApproveRenewalAsync(client, tenantId, order.Id);

        // Wait for AWAITING_CONFIRMATION + Ops ticket
        var held = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantId)).FirstOrDefault(r => r.Id == order.Id),
            o => o?.Status == "AWAITING_CONFIRMATION");
        Assert.NotNull(held);
        Assert.Equal(1, held!.AttemptCount);
        Assert.Single(held.Transactions);
        Assert.Equal("TIMED_OUT", held.Transactions[0].Status);

        var ticket = await PollUntilAsync(
            async () => (await ListExceptionsAsync(client, tenantId)).FirstOrDefault(t => t.RenewalOrderId == order.Id),
            t => t is not null);
        Assert.NotNull(ticket);
        Assert.Equal("PAYMENT_TIMEOUT", ticket!.Category);
        Assert.Equal("OPEN", ticket.Status);

        // Brief dwell to prove zero auto-retry occurred
        await Task.Delay(1200);
        var afterDwell = (await ListRenewalsAsync(client, tenantId)).Single(r => r.Id == order.Id);
        Assert.Equal("AWAITING_CONFIRMATION", afterDwell.Status);
        Assert.Equal(1, afterDwell.AttemptCount);
        Assert.Single(afterDwell.Transactions);
    }

    [Fact]
    public async Task BulkCsv_PartialFailAndInsufficientFunds_WritesRealSftpCsvAndSupportsControlledRetry()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"Bulk PartialFail {Guid.NewGuid():N}");
        await SetMockModeAsync(client, "BULK_CSV", "PARTIAL_FAIL");

        // Create and approve 5 US Patent renewals
        var orderIds = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var created = await CreateAssetAsync(client, tenantId, "PATENT", "US", "2026-01-15", null);
            var firstWindow = created.Asset.DocketEvents.Single(e => e.WindowLabel == "US-3.5YR");
            await VerifyDocketEventAsync(client, tenantId, firstWindow.Id);

            var order = await PollUntilAsync(
                async () => (await ListRenewalsAsync(client, tenantId)).FirstOrDefault(r => r.DocketEventId == firstWindow.Id),
                o => o is not null);
            Assert.NotNull(order);
            await InstructRenewalAsync(client, tenantId, order!.Id, "PAY");
            await ApproveRenewalAsync(client, tenantId, order.Id);
            orderIds.Add(order.Id);
        }

        // Flush batch -> 4 of 5 CONFIRMED_PAID, 1 of 5 EXCEPTION
        using var dispatchReq = CreateEmptyRequest(HttpMethod.Post, "/api/v1/renewals/bulk/dispatch", tenantId, "ops-1", Roles.PlatformOps);
        var dispatchResp = await client.SendAsync(dispatchReq);
        Assert.Equal(HttpStatusCode.OK, dispatchResp.StatusCode);

        var batchResult = await dispatchResp.Content.ReadFromJsonAsync<BulkDispatchResultDto>();
        Assert.NotNull(batchResult);
        Assert.Equal(5, batchResult!.TotalProcessed);
        Assert.Equal(4, batchResult.ConfirmedCount);
        Assert.Equal(1, batchResult.ExceptionCount);
        Assert.False(string.IsNullOrWhiteSpace(batchResult.BatchId));

        // Verify CSV actually landed in atmoz/sftp /upload
        using (var sftp = new SftpClient(fixture.SftpHost, fixture.SftpPort, "pto_bulk", "pto_local_pass"))
        {
            sftp.Connect();
            var files = sftp.ListDirectory("/upload").Select(f => f.Name).ToList();
            Assert.Contains(files, f => f.Contains(batchResult.BatchId!, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".csv"));
            sftp.Disconnect();
        }

        // Switch mode to SUCCESS and resolve the 1 failed ticket via OPS_ADMIN alias with CONTROLLED_RETRY
        var failedOrder = batchResult.Orders.Single(o => o.Status == "EXCEPTION");
        var openTicket = (await ListExceptionsAsync(client, tenantId)).Single(t => t.RenewalOrderId == failedOrder.Id && t.Status == "OPEN");
        Assert.Equal("PARTIAL_BATCH_FAILURE", openTicket.Category);

        await SetMockModeAsync(client, "BULK_CSV", "SUCCESS");

        using var resolveReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/ops/exceptions/{openTicket.Id}/resolve",
            tenantId,
            "ops-admin-1",
            Roles.OpsAdmin,
            new { action = "CONTROLLED_RETRY", notes = "Retrying isolated failed item in fresh batch." });
        var resolveResp = await client.SendAsync(resolveReq);
        Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);

        // Flush retry batch -> attempt 2 mints new IdempotencyKey and confirms paid
        using var retryDispatchReq = CreateEmptyRequest(HttpMethod.Post, "/api/v1/renewals/bulk/dispatch", tenantId, "ops-1", Roles.PlatformOps);
        var retryDispatchResp = await client.SendAsync(retryDispatchReq);
        Assert.Equal(HttpStatusCode.OK, retryDispatchResp.StatusCode);

        var retriedOrder = (await ListRenewalsAsync(client, tenantId)).Single(r => r.Id == failedOrder.Id);
        Assert.Equal("CONFIRMED_PAID", retriedOrder.Status);
        Assert.Equal(2, retriedOrder.AttemptCount);
        Assert.Equal(2, retriedOrder.Transactions.Count);
        Assert.Equal($"{failedOrder.Id:N}:2", retriedOrder.Transactions.Last().IdempotencyKey);
    }

    [Fact]
    public async Task LocalAgent_FeeVariance_RoutesToOpsAndResolvesWithManualReceiptOrVarianceApproval()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"Agent Variance {Guid.NewGuid():N}");
        await SetMockModeAsync(client, "LOCAL_AGENT", "FEE_VARIANCE");

        // JP Patent -> routed to LOCAL_AGENT
        var created = await CreateAssetAsync(client, tenantId, "PATENT", "JP", "2025-04-01", null);
        var ev = Assert.Single(created.Asset.DocketEvents);
        await VerifyDocketEventAsync(client, tenantId, ev.Id);

        var order = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantId)).FirstOrDefault(r => r.DocketEventId == ev.Id),
            o => o is not null);
        Assert.NotNull(order);
        Assert.Equal("LOCAL_AGENT", order!.Channel);

        await InstructRenewalAsync(client, tenantId, order.Id, "PAY");
        await ApproveRenewalAsync(client, tenantId, order.Id);

        var excOrder = await PollUntilAsync(
            async () => (await ListRenewalsAsync(client, tenantId)).FirstOrDefault(r => r.Id == order.Id),
            o => o?.Status == "EXCEPTION");
        Assert.NotNull(excOrder);
        Assert.Equal(order.QuotedPtoFeeMinorUnits + 12_000L, excOrder!.ActualPtoFeeMinorUnits);

        var ticket = await PollUntilAsync(
            async () => (await ListExceptionsAsync(client, tenantId)).FirstOrDefault(t => t.RenewalOrderId == order.Id),
            t => t is not null);
        Assert.NotNull(ticket);
        Assert.Equal("FEE_VARIANCE", ticket!.Category);

        // Ops uploads manual Agent Receipt PDF (ownerType = PTO_TRANSACTION) then resolves ticket with MANUAL_RECEIPT
        var txId = excOrder.Transactions.Last().Id;
        var uploadedReceipt = await UploadPdfAsync(client, tenantId, "PTO_TRANSACTION", txId, "jp-agent-receipt.pdf");

        using var resolveReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/ops/exceptions/{ticket.Id}/resolve",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new
            {
                action = "MANUAL_RECEIPT",
                receiptDocumentId = uploadedReceipt.Id,
                externalReceiptReference = "JP-AGENT-MANUAL-99",
                notes = "Verified foreign agent FX receipt."
            });
        var resolveResp = await client.SendAsync(resolveReq);
        Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);

        var resolved = await resolveResp.Content.ReadFromJsonAsync<ResolveExceptionResultDto>();
        Assert.NotNull(resolved);
        Assert.Equal("RESOLVED", resolved!.Ticket.Status);
        Assert.Equal("CONFIRMED_PAID", resolved.RenewalOrder.Status);
        Assert.Equal(uploadedReceipt.Id, resolved.RenewalOrder.ConfirmedReceiptDocumentId);

        // Verify RenewalInvoice reflects actual PTO fee (95_000 + 12_000 = 107_000) + Agent (15_000) + Service (15_000) = 137_000
        var invoices = await ListInvoicesAsync(client, tenantId, "RENEWAL");
        var inv = Assert.Single(invoices);
        Assert.Equal(137_000L, inv.TotalAmountMinorUnits);
        Assert.Contains(inv.LineItems, li => li.Category == "PASS_THROUGH_PTO_FEE" && li.LineTotalMinorUnits == 107_000L);
        Assert.Contains(inv.LineItems, li => li.Category == "PASS_THROUGH_AGENT_FEE" && li.LineTotalMinorUnits == 15_000L);
        Assert.Contains(inv.LineItems, li => li.Category == "PLATFORM_SERVICE_FEE" && li.LineTotalMinorUnits == 15_000L);
    }

    private static async Task<T?> PollUntilAsync<T>(Func<Task<T?>> fetch, Func<T?, bool> predicate, int maxAttempts = 40)
    {
        for (var i = 0; i < maxAttempts; i++)
        {
            var value = await fetch();
            if (predicate(value))
            {
                return value;
            }

            await Task.Delay(250);
        }

        return await fetch();
    }

    private static async Task<Guid> OnboardTenantAsync(HttpClient client, string legalName)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenants")
        {
            Content = JsonContent.Create(new
            {
                legalName,
                adminFullName = "Ada Lovelace",
                billingEmail = "billing@example.com",
                countryCode = "US",
                paymentMethodBrand = "VISA",
                paymentMethodLast4 = "4242",
                paymentMethodToken = "tok_mock_slice3"
            })
        };
        req.Headers.Add("X-Actor-Id", "system-onboarding");
        req.Headers.Add("X-Role", Roles.System);

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>())!.TenantId;
    }

    private static async Task<CreateAssetResultDto> CreateAssetAsync(
        HttpClient client, Guid tenantId, string assetType, string jur, string grantDate, string? filingDate)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType,
            jurisdictionCode = jur,
            title = $"{jur} {assetType} {Guid.NewGuid():N}",
            officialNumber = $"{jur}{Random.Shared.Next(10000000, 99999999)}",
            grantDate,
            filingDate
        });
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<CreateAssetResultDto>())!;
    }

    private static async Task VerifyDocketEventAsync(HttpClient client, Guid tenantId, Guid eventId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/docket-events/{eventId}/verify", tenantId, "ip-1", Roles.IpManager);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private static async Task InstructRenewalAsync(HttpClient client, Guid tenantId, Guid orderId, string decision)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, $"/api/v1/renewals/{orderId}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision });
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private static async Task ApproveRenewalAsync(HttpClient client, Guid tenantId, Guid orderId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{orderId}/approve", tenantId, "fin-1", Roles.FinanceApprover);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private static async Task SetMockModeAsync(HttpClient client, string channel, string mode)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/mocks/pto/{channel}/mode")
        {
            Content = JsonContent.Create(new { mode })
        };
        req.Headers.Add("X-Actor-Id", "qa-runner");
        req.Headers.Add("X-Role", Roles.PlatformOps);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private static async Task<DocumentAttachmentDto> UploadPdfAsync(
        HttpClient client, Guid tenantId, string ownerType, Guid ownerId, string fileName)
    {
        using var req = CreateEmptyRequest(HttpMethod.Post, "/api/v1/documents", tenantId, "ops-1", Roles.PlatformOps);
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(ownerType), "ownerType");
        form.Add(new StringContent(ownerId.ToString()), "ownerId");
        var content = new ByteArrayContent(MinimalPdfBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(content, "file", fileName);
        req.Content = form;

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<DocumentAttachmentDto>())!;
    }

    private static async Task<List<RenewalOrderDto>> ListRenewalsAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "fin-1", Roles.FinanceApprover);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<List<RenewalOrderDto>>())!;
    }

    private static async Task<List<IpAssetDto>> ListAssetsAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<List<IpAssetDto>>())!;
    }

    private static async Task<List<ExceptionTicketSummary>> ListExceptionsAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/ops/exceptions", tenantId, "ops-1", Roles.PlatformOps);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<List<ExceptionTicketSummary>>())!;
    }

    private static async Task<List<InvoiceDto>> ListInvoicesAsync(HttpClient client, Guid tenantId, string? type)
    {
        var path = string.IsNullOrWhiteSpace(type) ? "/api/v1/invoices" : $"/api/v1/invoices?type={type}";
        using var req = CreateEmptyRequest(HttpMethod.Get, path, tenantId, "fin-1", Roles.FinanceApprover);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<List<InvoiceDto>>())!;
    }

    private static HttpRequestMessage CreateJsonRequest(
        HttpMethod method, string path, Guid tenantId, string actorId, string role, object body)
    {
        var req = CreateEmptyRequest(method, path, tenantId, actorId, role);
        req.Content = JsonContent.Create(body);
        return req;
    }

    private static HttpRequestMessage CreateEmptyRequest(
        HttpMethod method, string path, Guid tenantId, string actorId, string role)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("X-Tenant-Id", tenantId.ToString());
        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return req;
    }
}
