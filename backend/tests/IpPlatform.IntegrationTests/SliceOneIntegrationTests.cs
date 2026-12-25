using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Npgsql;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceOneIntegrationTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task HealthEndpoints_ReturnOkWhenPostgresAndRabbitMqAreReady()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await WaitForReadyAsync(client);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var body = await ready.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnboardTenant_CreatesTenantSubscriptionInvoiceOutboxAndAuditEntriesAtomically()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var legalName = $"Acme Robotics {Guid.NewGuid():N}";
        using var request = CreateOnboardRequest(legalName, Roles.System, "system-onboarding");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<OnboardTenantResultDto>();
        Assert.NotNull(result);
        Assert.Equal("STANDARD", result.PlanTier);
        Assert.Equal(50_000L, result.MonthlyAmountMinorUnits);
        Assert.Equal("USD", result.Currency);
        Assert.Equal("SOFTWARE", result.InitialInvoice.InvoiceType);
        Assert.Equal(50_000L, result.InitialInvoice.TotalAmountMinorUnits);
        Assert.Single(result.InitialInvoice.LineItems);
        Assert.Equal("SUBSCRIPTION", result.InitialInvoice.LineItems[0].Category);

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        var outboxCount = await ExecuteScalarAsync<long>(
            conn,
            "SELECT COUNT(*) FROM tenancy.outbox_messages WHERE tenant_id = @tid;",
            result.TenantId);
        Assert.Equal(1L, outboxCount);

        var auditActions = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT action, actor_id, before_json::text, after_json::text FROM ops.audit_entries WHERE tenant_id = @tid ORDER BY occurred_at_utc;";
            cmd.Parameters.AddWithValue("tid", result.TenantId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                auditActions.Add(reader.GetString(0));
                Assert.Equal("system-onboarding", reader.GetString(1));
                Assert.True(reader.IsDBNull(2)); // Added entities have null before_json
                Assert.False(string.IsNullOrWhiteSpace(reader.GetString(3)));
            }
        }

        Assert.Contains("TENANT_ONBOARDED", auditActions);
        Assert.Contains("SUBSCRIPTION_ACTIVATED", auditActions);
        Assert.Contains("SOFTWARE_INVOICE_ISSUED", auditActions);
    }

    [Fact]
    public async Task OnboardTenant_RejectsNonSystemRoleAndDuplicateLegalName()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var forbiddenName = $"Forbidden Corp {Guid.NewGuid():N}";
        using var forbiddenReq = CreateOnboardRequest(forbiddenName, Roles.CompanyAdmin, "admin-1");
        var forbiddenResp = await client.SendAsync(forbiddenReq);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        var dupName = $"Duplicate Corp {Guid.NewGuid():N}";
        using var firstReq = CreateOnboardRequest(dupName, Roles.System, "system-onboarding");
        var firstResp = await client.SendAsync(firstReq);
        Assert.Equal(HttpStatusCode.Created, firstResp.StatusCode);

        using var secondReq = CreateOnboardRequest(dupName.ToUpperInvariant(), Roles.System, "system-onboarding");
        var secondResp = await client.SendAsync(secondReq);
        Assert.Equal(HttpStatusCode.Conflict, secondResp.StatusCode);
    }

    [Fact]
    public async Task OnboardTenant_RollsBackAllTenancyRowsWhenAuditWriteFails()
    {
        await using var factory = fixture.CreateFactory(services => services.ReplaceAuditWriterWithFailure());
        using var client = factory.CreateClient();

        var rollbackName = $"Rollback Robotics {Guid.NewGuid():N}";
        using var req = CreateOnboardRequest(rollbackName, Roles.System, "system-onboarding");
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM tenancy.tenants WHERE legal_name = @name;";
        cmd.Parameters.AddWithValue("name", rollbackName);
        var count = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
        Assert.Equal(0L, count);
    }

    [Fact]
    public async Task GetInvoices_EnforcesStrictTenantIsolationAndRoleChecks()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenantA = await OnboardAsync(client, $"Tenant Alpha {Guid.NewGuid():N}");
        var tenantB = await OnboardAsync(client, $"Tenant Beta {Guid.NewGuid():N}");

        // Tenant A sees ONLY Tenant A's invoice
        using var tenantAReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/invoices?type=SOFTWARE");
        tenantAReq.Headers.Add("X-Tenant-Id", tenantA.TenantId.ToString());
        tenantAReq.Headers.Add("X-Actor-Id", "finance-a");
        tenantAReq.Headers.Add("X-Role", Roles.FinanceApprover);

        var tenantAResp = await client.SendAsync(tenantAReq);
        Assert.Equal(HttpStatusCode.OK, tenantAResp.StatusCode);
        var tenantAInvoices = await tenantAResp.Content.ReadFromJsonAsync<List<InvoiceDto>>();
        Assert.NotNull(tenantAInvoices);
        Assert.Single(tenantAInvoices);
        Assert.All(tenantAInvoices, inv => Assert.Equal(tenantA.TenantId, inv.TenantId));
        Assert.DoesNotContain(tenantAInvoices, inv => inv.TenantId == tenantB.TenantId);

        // Missing X-Tenant-Id -> 400
        using var missingTenantReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/invoices");
        missingTenantReq.Headers.Add("X-Actor-Id", "finance-a");
        missingTenantReq.Headers.Add("X-Role", Roles.FinanceApprover);
        var missingTenantResp = await client.SendAsync(missingTenantReq);
        Assert.Equal(HttpStatusCode.BadRequest, missingTenantResp.StatusCode);

        // IP_MANAGER -> 403
        using var forbiddenRoleReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/invoices");
        forbiddenRoleReq.Headers.Add("X-Tenant-Id", tenantA.TenantId.ToString());
        forbiddenRoleReq.Headers.Add("X-Actor-Id", "ip-mgr-a");
        forbiddenRoleReq.Headers.Add("X-Role", Roles.IpManager);
        var forbiddenRoleResp = await client.SendAsync(forbiddenRoleReq);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRoleResp.StatusCode);
    }

    [Fact]
    public async Task AuditEntries_RejectUpdateAndDeleteViaDatabaseTrigger()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var tenant = await OnboardAsync(client, $"Audit Shield {Guid.NewGuid():N}");

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        var updateEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE ops.audit_entries SET reason = 'tampered' WHERE tenant_id = @tid;";
            cmd.Parameters.AddWithValue("tid", tenant.TenantId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("insert-only", updateEx.MessageText, StringComparison.OrdinalIgnoreCase);

        var deleteEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ops.audit_entries WHERE tenant_id = @tid;";
            cmd.Parameters.AddWithValue("tid", tenant.TenantId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("insert-only", deleteEx.MessageText, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<OnboardTenantResultDto> OnboardAsync(HttpClient client, string legalName)
    {
        using var req = CreateOnboardRequest(legalName, Roles.System, "system-onboarding");
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var dto = await resp.Content.ReadFromJsonAsync<OnboardTenantResultDto>();
        return dto ?? throw new InvalidOperationException("Expected onboarding response DTO.");
    }

    private static HttpRequestMessage CreateOnboardRequest(string legalName, string role, string actorId)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenants")
        {
            Content = JsonContent.Create(new
            {
                legalName,
                adminFullName = "Ada Lovelace",
                billingEmail = "billing@example.com",
                countryCode = "US",
                paymentMethodBrand = "VISA",
                paymentMethodLast4 = "4242",
                paymentMethodToken = "tok_mock_sandbox_001"
            })
        };
        req.Headers.Add("X-Actor-Id", actorId);
        req.Headers.Add("X-Role", role);
        return req;
    }

    private static async Task<HttpResponseMessage> WaitForReadyAsync(HttpClient client)
    {
        HttpResponseMessage last = new(HttpStatusCode.ServiceUnavailable);
        for (var i = 0; i < 20; i++)
        {
            last = await client.GetAsync("/health/ready");
            if (last.StatusCode == HttpStatusCode.OK)
            {
                return last;
            }

            await Task.Delay(500);
        }

        return last;
    }

    private static async Task<T> ExecuteScalarAsync<T>(NpgsqlConnection conn, string sql, Guid tenantId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("tid", tenantId);
        var value = await cmd.ExecuteScalarAsync();
        return (T)Convert.ChangeType(value!, typeof(T));
    }
}
