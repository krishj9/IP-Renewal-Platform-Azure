using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Npgsql;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceTwoIntegrationTests(IntegrationTestFixture fixture)
{
    private static readonly byte[] MinimalPdfBytes = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n");

    [Fact]
    public async Task HealthReady_ReportsPostgresRabbitMqAndBlobStorageHealthy()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        HttpResponseMessage? response = null;
        for (var i = 0; i < 15; i++)
        {
            response = await client.GetAsync("/health/ready");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                break;
            }

            await Task.Delay(500);
        }

        Assert.NotNull(response);
        Assert.Equal(HttpStatusCode.OK, response!.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("postgres", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rabbitmq", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("blob_storage", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsset_AndVerifyDocketEvent_WritesAuditAndOutboxAtomically()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantId = await OnboardTenantAsync(client, $"Docketing Co {Guid.NewGuid():N}");

        using var createReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/assets",
            tenantId,
            "ip-mgr-1",
            Roles.IpManager,
            new
            {
                assetType = "PATENT",
                jurisdictionCode = "US",
                title = "Solid-State Lidar Array",
                officialNumber = $"US{Random.Shared.Next(10000000, 99999999)}B2",
                grantDate = "2026-01-15",
                filingDate = "2024-03-01"
            });

        var createResp = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var created = await createResp.Content.ReadFromJsonAsync<CreateAssetResultDto>();
        Assert.NotNull(created);
        Assert.Equal(3, created!.Asset.DocketEvents.Count);
        Assert.All(created.Asset.DocketEvents, e => Assert.Equal("UNVERIFIED", e.VerificationStatus));

        // 3.5yr from 2026-01-15 is 2029-07-15 (Sunday) -> rolled over to 2029-07-16 (Monday)
        var firstWindow = created.Asset.DocketEvents.Single(e => e.WindowLabel == "US-3.5YR");
        Assert.Equal(new DateOnly(2029, 7, 15), firstWindow.RawDueDate);
        Assert.Equal(new DateOnly(2029, 7, 16), firstWindow.DueDate);

        // Role enforcement: FINANCE_APPROVER cannot verify
        using var forbiddenReq = CreateEmptyRequest(
            HttpMethod.Post,
            $"/api/v1/docket-events/{firstWindow.Id}/verify",
            tenantId,
            "fin-1",
            Roles.FinanceApprover);
        var forbiddenResp = await client.SendAsync(forbiddenReq);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // Verify as IP_MANAGER
        using var verifyReq = CreateEmptyRequest(
            HttpMethod.Post,
            $"/api/v1/docket-events/{firstWindow.Id}/verify",
            tenantId,
            "ip-mgr-1",
            Roles.IpManager);
        var verifyResp = await client.SendAsync(verifyReq);
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);

        var verified = await verifyResp.Content.ReadFromJsonAsync<VerifyDocketEventResultDto>();
        Assert.NotNull(verified);
        Assert.Equal("VERIFIED", verified!.DocketEvent.VerificationStatus);
        Assert.Equal("ip-mgr-1", verified.DocketEvent.VerifiedByActorId);

        // Double verify -> 409 Conflict
        using var repeatReq = CreateEmptyRequest(
            HttpMethod.Post,
            $"/api/v1/docket-events/{firstWindow.Id}/verify",
            tenantId,
            "ip-mgr-2",
            Roles.IpManager);
        var repeatResp = await client.SendAsync(repeatReq);
        Assert.Equal(HttpStatusCode.Conflict, repeatResp.StatusCode);

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        var outboxCount = await ExecuteScalarAsync<long>(
            conn,
            "SELECT COUNT(*) FROM docketing.outbox_messages WHERE tenant_id = @tid;",
            tenantId);
        Assert.Equal(1L, outboxCount);

        var verifiedAuditCount = await ExecuteScalarAsync<long>(
            conn,
            "SELECT COUNT(*) FROM ops.audit_entries WHERE tenant_id = @tid AND action = 'DOCKET_EVENT_VERIFIED';",
            tenantId);
        Assert.Equal(1L, verifiedAuditCount);
    }

    [Fact]
    public async Task VerifyDocketEvent_RollsBackStateAndOutbox_WhenAuditWriteFails()
    {
        Guid tenantId;
        Guid docketEventId;

        await using (var healthyFactory = fixture.CreateFactory())
        using (var client = healthyFactory.CreateClient())
        {
            tenantId = await OnboardTenantAsync(client, $"Rollback Docketing {Guid.NewGuid():N}");
            using var createReq = CreateJsonRequest(
                HttpMethod.Post,
                "/api/v1/assets",
                tenantId,
                "ip-mgr-1",
                Roles.IpManager,
                new
                {
                    assetType = "TRADEMARK",
                    jurisdictionCode = "US",
                    title = "ACME SHIELD",
                    officialNumber = $"TM{Random.Shared.Next(1000000, 9999999)}",
                    grantDate = "2026-01-15"
                });

            var createResp = await client.SendAsync(createReq);
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            var created = await createResp.Content.ReadFromJsonAsync<CreateAssetResultDto>();
            docketEventId = created!.Asset.DocketEvents.Single().Id;
        }

        await using (var failingFactory = fixture.CreateFactory(s => s.ReplaceAuditWriterWithFailure()))
        using (var failingClient = failingFactory.CreateClient())
        {
            using var verifyReq = CreateEmptyRequest(
                HttpMethod.Post,
                $"/api/v1/docket-events/{docketEventId}/verify",
                tenantId,
                "ip-mgr-1",
                Roles.IpManager);
            var resp = await failingClient.SendAsync(verifyReq);
            Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        }

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        var status = await ExecuteScalarAsync<string>(
            conn,
            "SELECT verification_status FROM docketing.docket_events WHERE id = @id;",
            docketEventId);
        Assert.Equal("UNVERIFIED", status);

        var outboxCount = await ExecuteScalarAsync<long>(
            conn,
            "SELECT COUNT(*) FROM docketing.outbox_messages WHERE tenant_id = @tid;",
            tenantId);
        Assert.Equal(0L, outboxCount);
    }

    [Fact]
    public async Task UploadAndDownloadPdf_WithAzurite_ComputesSha256_AndBlocksCrossTenantAccess()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantA = await OnboardTenantAsync(client, $"Tenant A IP {Guid.NewGuid():N}");
        var tenantB = await OnboardTenantAsync(client, $"Tenant B IP {Guid.NewGuid():N}");

        // Tenant A creates asset
        using var createReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/assets",
            tenantA,
            "ip-mgr-a",
            Roles.IpManager,
            new
            {
                assetType = "PATENT",
                jurisdictionCode = "EP",
                title = "Cryogenic Valve",
                officialNumber = $"EP{Random.Shared.Next(1000000, 9999999)}",
                grantDate = "2025-06-01",
                filingDate = "2022-05-10"
            });

        var createResp = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<CreateAssetResultDto>();
        var assetAId = created!.Asset.Id;
        var eventAId = created.Asset.DocketEvents.Single().Id;

        // Invalid non-PDF spoofed upload -> 400 Bad Request
        using var spoofedReq = CreateMultipartUploadRequest(
            tenantA,
            "ip-mgr-a",
            Roles.IpManager,
            "ASSET",
            assetAId,
            "fake.pdf",
            "application/pdf",
            Encoding.ASCII.GetBytes("not actually a pdf"));
        var spoofedResp = await client.SendAsync(spoofedReq);
        Assert.Equal(HttpStatusCode.BadRequest, spoofedResp.StatusCode);

        // Valid PDF upload -> Azurite
        using var uploadReq = CreateMultipartUploadRequest(
            tenantA,
            "ip-mgr-a",
            Roles.IpManager,
            "ASSET",
            assetAId,
            "grant-certificate.pdf",
            "application/pdf",
            MinimalPdfBytes);
        var uploadResp = await client.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);

        var uploaded = await uploadResp.Content.ReadFromJsonAsync<DocumentAttachmentDto>();
        Assert.NotNull(uploaded);
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(MinimalPdfBytes));
        Assert.Equal(expectedHash, uploaded!.Sha256Hash);
        Assert.Equal(MinimalPdfBytes.Length, uploaded.FileSizeBytes);

        // Tenant A downloads own PDF as FINANCE_APPROVER -> 200 OK with identical bytes
        using var downloadAReq = CreateEmptyRequest(
            HttpMethod.Get,
            $"/api/v1/documents/{uploaded.Id}/download",
            tenantA,
            "fin-a",
            Roles.FinanceApprover);
        var downloadAResp = await client.SendAsync(downloadAReq);
        Assert.Equal(HttpStatusCode.OK, downloadAResp.StatusCode);
        Assert.Equal("application/pdf", downloadAResp.Content.Headers.ContentType?.MediaType);
        var downloadedBytes = await downloadAResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(MinimalPdfBytes, downloadedBytes);

        // Tenant B sees empty portfolio
        using var listBReq = CreateEmptyRequest(
            HttpMethod.Get,
            "/api/v1/assets",
            tenantB,
            "ip-mgr-b",
            Roles.IpManager);
        var listBResp = await client.SendAsync(listBReq);
        Assert.Equal(HttpStatusCode.OK, listBResp.StatusCode);
        var tenantBAssets = await listBResp.Content.ReadFromJsonAsync<List<IpAssetDto>>();
        Assert.Empty(tenantBAssets!);

        // Tenant B cannot verify Tenant A's docket event -> 404
        using var verifyBReq = CreateEmptyRequest(
            HttpMethod.Post,
            $"/api/v1/docket-events/{eventAId}/verify",
            tenantB,
            "ip-mgr-b",
            Roles.IpManager);
        var verifyBResp = await client.SendAsync(verifyBReq);
        Assert.Equal(HttpStatusCode.NotFound, verifyBResp.StatusCode);

        // Tenant B cannot download Tenant A's PDF -> 404 (zero data leakage)
        using var downloadBReq = CreateEmptyRequest(
            HttpMethod.Get,
            $"/api/v1/documents/{uploaded.Id}/download",
            tenantB,
            "ip-mgr-b",
            Roles.IpManager);
        var downloadBResp = await client.SendAsync(downloadBReq);
        Assert.Equal(HttpStatusCode.NotFound, downloadBResp.StatusCode);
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
                paymentMethodToken = "tok_mock_slice2"
            })
        };
        req.Headers.Add("X-Actor-Id", "system-onboarding");
        req.Headers.Add("X-Role", Roles.System);

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var result = await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>();
        return result!.TenantId;
    }

    private static HttpRequestMessage CreateJsonRequest(
        HttpMethod method,
        string path,
        Guid tenantId,
        string actorId,
        string role,
        object body)
    {
        var req = CreateEmptyRequest(method, path, tenantId, actorId, role);
        req.Content = JsonContent.Create(body);
        return req;
    }

    private static HttpRequestMessage CreateEmptyRequest(
        HttpMethod method,
        string path,
        Guid tenantId,
        string actorId,
        string role)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("X-Tenant-Id", tenantId.ToString());
        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return req;
    }

    private static HttpRequestMessage CreateMultipartUploadRequest(
        Guid tenantId,
        string actorId,
        string role,
        string ownerType,
        Guid ownerId,
        string fileName,
        string contentType,
        byte[] contentBytes)
    {
        var req = CreateEmptyRequest(HttpMethod.Post, "/api/v1/documents", tenantId, actorId, role);
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(ownerType), "ownerType");
        form.Add(new StringContent(ownerId.ToString()), "ownerId");

        var fileContent = new ByteArrayContent(contentBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "file", fileName);

        req.Content = form;
        return req;
    }

    private static async Task<T> ExecuteScalarAsync<T>(NpgsqlConnection conn, string sql, Guid paramValue)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue(sql.Contains("@tid") ? "tid" : "id", paramValue);
        var result = await cmd.ExecuteScalarAsync();
        return (T)Convert.ChangeType(result!, typeof(T));
    }
}
