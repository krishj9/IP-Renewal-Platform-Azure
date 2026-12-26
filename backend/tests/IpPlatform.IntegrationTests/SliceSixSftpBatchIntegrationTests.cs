using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;
using IpPlatform.Modules.Payments.Infrastructure.Security;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceSixSftpBatchIntegrationTests(IntegrationTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task NachaGenerator_And_PgpCrypto_EnforceStrict94ByteBlock10_CtxAddenda_AndTamperDetection()
    {
        var generator = new NachaFileGenerator();
        var now = new DateTimeOffset(2026, 12, 26, 15, 30, 0, TimeSpan.Zero);

        var ctxFile = generator.Generate("BATCHCTX1", 'B', now, [
            new NachaEntryInstruction(
                Guid.CreateVersion7(),
                "ordctx1:1",
                "071000013",
                "987654321001",
                "USPTO FEE ACCT",
                "US-3.5YR",
                Money.Usd(200_000),
                "021000020000001",
                "CTX",
                [
                    "RMR*IV*US-3.5YR*200000*USD\\",
                    "REF*IK*ordctx1:1*PAT*US10987654\\"
                ])
        ]);

        var lines = Encoding.ASCII.GetString(ctxFile.PlaintextUtf8Bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length % 10 == 0, $"Expected block-10 line count, got {lines.Length}");
        Assert.All(lines, l => Assert.Equal(94, l.Length));
        // Record 6 for CTX encodes 4-digit addenda count "0002" at 1-indexed positions 55-58 (0-indexed 54..58)
        var rec6 = Assert.Single(lines, l => l.StartsWith("622", StringComparison.Ordinal));
        Assert.Equal("0002", rec6.Substring(54, 4));
        Assert.Equal(2, lines.Count(l => l.StartsWith("705", StringComparison.Ordinal)));

        // OpenPGP encrypt/sign -> decrypt/verify round-trip + tamper detection
        var pgp = new PgpCryptoService();
        var encrypted = await pgp.EncryptAndSignAsync(ctxFile.PlaintextFileName, ctxFile.PlaintextUtf8Bytes, "bank");
        Assert.DoesNotContain("USPTO FEE ACCT", Encoding.ASCII.GetString(encrypted.CiphertextBytes));

        var decrypted = await pgp.DecryptAndVerifySignatureAsync(encrypted.CiphertextBytes, "platform-self-test");
        Assert.Equal(ctxFile.PlaintextUtf8Bytes, decrypted);

        // Flip a byte in ciphertext -> must fail integrity / signature verification!
        var tampered = encrypted.CiphertextBytes.ToArray();
        tampered[tampered.Length / 2] ^= 0xFF;
        await Assert.ThrowsAsync<DomainException>(() =>
            pgp.DecryptAndVerifySignatureAsync(tampered, "platform-self-test"));
    }

    [Fact]
    public async Task NachaBatch_ThreeApprovedOrders_UploadsEncryptedPgpToSftp_HandlesAckAndIsolatesR02Return()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"NachaTenant {Guid.NewGuid():N}");

        // Create 3 US patents (BULK_CSV stays APPROVED without auto-dispatching) -> verify -> instruct PAY -> Finance Approve
        var orderIds = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            orderIds.Add(await CreateApprovedUsOrderAsync(client, tenantId, i + 1));
        }

        // Dispatch all 3 APPROVED orders into a PGP-encrypted 94-char NACHA CCD batch on atmoz/sftp
        using var dispatchReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/payments/batches/nacha/dispatch",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { secCode = "CCD", renewalOrderIds = orderIds });
        var dispatchResp = await client.SendAsync(dispatchReq);
        Assert.Equal(HttpStatusCode.Created, dispatchResp.StatusCode);

        var batch = await dispatchResp.Content.ReadFromJsonAsync<DisbursementBatchDto>(JsonOptions);
        Assert.NotNull(batch);
        Assert.Equal("UPLOADED_AWAITING_ACK", batch!.Status);
        Assert.Equal(3, batch.RecordCount);
        Assert.EndsWith(".ach.pgp", batch.EncryptedFileName);
        Assert.Equal(10, batch.EntryHash!.Length);

        // Verify .ach.pgp and .ach.pgp.sha256 exist on SFTP and plaintext does NOT appear in ciphertext!
        var sftp = factory.Services.GetRequiredService<IBankSftpTransport>();
        var encRel = $"outbound/nacha/{batch.EncryptedFileName}";
        Assert.True(await sftp.FileExistsAsync(encRel));
        Assert.True(await sftp.FileExistsAsync($"{encRel}.sha256"));
        var cipherBytes = await sftp.ReadFileRawAsync(encRel);
        Assert.DoesNotContain("IP PLATFORM TREASURY", Encoding.ASCII.GetString(cipherBytes));

        // Stage 1: Simulate PGP-signed Bank ACK -> ACCEPTED_BY_BANK
        using var ackReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/mocks/bank-sftp/simulate-inbound",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { fileKind = "ACK", batchNumber = batch.BatchNumber });
        var ackResp = await client.SendAsync(ackReq);
        Assert.Equal(HttpStatusCode.OK, ackResp.StatusCode);

        var batchesAfterAck = await ListBatchesAsync(client, tenantId);
        Assert.Equal("ACCEPTED_BY_BANK", Assert.Single(batchesAfterAck, b => b.Id == batch.Id).Status);

        // Stage 2: Drop PGP-signed NACHA 799 Return (R02) for Item #2 -> only Item #2 RETURNED, Items #1 & #3 SETTLED!
        var item2Trace = batch.Items[1].TraceNumber;
        using var retReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/mocks/bank-sftp/simulate-inbound",
            tenantId,
            "ops-1",
            Roles.PlatformOps,
            new { fileKind = "NACHA_RETURN", traceOrIdempotencyKey = item2Trace, returnCode = "R02" });
        var retResp = await client.SendAsync(retReq);
        Assert.Equal(HttpStatusCode.OK, retResp.StatusCode);
        var retResult = await retResp.Content.ReadFromJsonAsync<BankInboundIngestionResultDto>(JsonOptions);
        Assert.Equal(1, retResult!.ExceptionsOpened);

        var afterReturn = Assert.Single(await ListBatchesAsync(client, tenantId), b => b.Id == batch.Id);
        Assert.Equal("PARTIALLY_SETTLED", afterReturn.Status);
        Assert.Equal("SETTLED", afterReturn.Items[0].Status);
        Assert.Equal("RETURNED", afterReturn.Items[1].Status);
        Assert.Equal("R02", afterReturn.Items[1].ReturnCode);
        Assert.Equal("SETTLED", afterReturn.Items[2].Status);

        using var excReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/ops/exceptions", tenantId, "ops-1", Roles.PlatformOps);
        var tickets = await (await client.SendAsync(excReq)).Content.ReadFromJsonAsync<List<ExceptionTicketSummary>>(JsonOptions);
        Assert.Contains(tickets!, t => t.RenewalOrderId == batch.Items[1].RenewalOrderId && t.Category == "ACH_RETURN_R02");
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
        var body = await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>(JsonOptions);
        return body!.TenantId;
    }

    private static async Task<Guid> CreateApprovedUsOrderAsync(HttpClient client, Guid tenantId, int idx)
    {
        using var assetReq = CreateJsonRequest(HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType = "PATENT",
            jurisdictionCode = "US",
            title = $"NACHA US Patent #{idx}",
            officialNumber = $"US-{idx}-{Guid.NewGuid():N}"[..16],
            grantDate = "2024-06-01",
            filingDate = "2022-01-15"
        });
        var assetResp = await client.SendAsync(assetReq);
        assetResp.EnsureSuccessStatusCode();
        var created = await assetResp.Content.ReadFromJsonAsync<CreateAssetResultDto>(JsonOptions);
        var docketId = created!.Asset.DocketEvents.First().Id;

        using var verifyReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/docket-events/{docketId}/verify", tenantId, "ip-1", Roles.IpManager);
        (await client.SendAsync(verifyReq)).EnsureSuccessStatusCode();

        RenewalOrderDto? order = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline && order is null)
        {
            using var listReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "ip-1", Roles.IpManager);
            var list = await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<List<RenewalOrderDto>>(JsonOptions);
            order = list?.FirstOrDefault(r => r.DocketEventId == docketId);
            if (order is null)
            {
                await Task.Delay(200);
            }
        }

        Assert.NotNull(order);

        using var instReq = CreateJsonRequest(HttpMethod.Post, $"/api/v1/renewals/{order!.Id}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision = "PAY" });
        (await client.SendAsync(instReq)).EnsureSuccessStatusCode();

        using var appReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantId, "fin-1", Roles.FinanceApprover);
        (await client.SendAsync(appReq)).EnsureSuccessStatusCode();

        return order.Id;
    }

    private static async Task<List<DisbursementBatchDto>> ListBatchesAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/payments/batches", tenantId, "ops-1", Roles.PlatformOps);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<DisbursementBatchDto>>(JsonOptions))!;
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
