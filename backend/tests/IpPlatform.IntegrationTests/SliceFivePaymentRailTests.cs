using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Host.Api.Endpoints;
using IpPlatform.IntegrationTests.Fixtures;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Infrastructure.Security;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using Xunit;

namespace IpPlatform.IntegrationTests;

[Collection("Integration")]
public sealed class SliceFivePaymentRailTests(IntegrationTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task CardRail_AuthCaptureHmacWebhook_MarksRenewalInvoicePaid_DeduplicatesAndHandlesChargeback()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var (tenantA, _) = await OnboardTenantAsync(client, $"CardRail A {Guid.NewGuid():N}");
        await SetRailModeAsync(client, "CREDIT_CARD_API", "SUCCESS");
        await SetPtoModeAsync(client, "API_REST", "SUCCESS");

        // Confirm an EP renewal to produce a RENEWAL invoice
        var renewalInvoice = await CreateConfirmedRenewalInvoiceAsync(client, tenantA);
        Assert.Equal("ISSUED", renewalInvoice.Status);

        // Register tokenized Card (PCI-DSS SAQ-A)
        var card = await RegisterInstrumentAsync(client, tenantA, new
        {
            instrumentType = "CARD",
            externalToken = $"pm_cc_{Guid.NewGuid():N}"[..20],
            brandOrBank = "VISA",
            last4 = "4242",
            routingNumber9Digits = (string?)null,
            expMonth = 12,
            expYear = 2029,
            instantVerified = true,
            isDefault = true
        });
        Assert.Equal("VERIFIED", card.VerificationStatus);

        // Phase 1: Authorize (manual capture)
        var auth = await CreateInstructionAsync(client, tenantA, new
        {
            rail = "CREDIT_CARD_API",
            instrumentId = card.Id,
            renewalOrderId = renewalInvoice.SubscriptionId,
            invoiceId = renewalInvoice.InvoiceId,
            invoiceKind = "RENEWAL",
            secCode = (string?)null,
            amountMinorUnits = renewalInvoice.TotalAmountMinorUnits,
            currency = renewalInvoice.Currency,
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });
        Assert.Equal("AUTHORIZED", auth.Status);
        Assert.NotNull(auth.ExternalTransactionId);
        Assert.Single(auth.Attempts);
        Assert.EndsWith(":AUTH:1", auth.Attempts[0].IdempotencyKey);

        // Phase 2: Explicit Capture
        using var capReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/payments/instructions/{auth.Id}/capture", tenantA, "fin-1", Roles.FinanceApprover);
        var capResp = await client.SendAsync(capReq);
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
        var captured = await capResp.Content.ReadFromJsonAsync<PaymentInstructionDto>(JsonOptions);
        Assert.NotNull(captured);
        Assert.Equal("CAPTURED", captured!.Status);

        // Negative security gate: invalid HMAC signature -> 401
        var eventId = $"evt_cap_{Guid.NewGuid():N}";
        var webhookBody = JsonSerializer.Serialize(new
        {
            event_id = eventId,
            event_type = "payment_intent.captured",
            external_transaction_id = auth.ExternalTransactionId,
            processor_fee_minor_units = 5105L,
            network_reference = "AUTH-847291"
        });
        var nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using var badSigResp = await SendSignedWebhookAsync(client, "card", webhookBody, nowTs, "v1=" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, badSigResp.StatusCode);

        // Negative security gate: expired replay timestamp (> 300s) -> 401
        var staleTs = nowTs - 600;
        var staleSig = ComputeHmac(HmacSha256WebhookVerifier.DefaultDevSigningSecret, staleTs, webhookBody);
        using var staleResp = await SendSignedWebhookAsync(client, "card", webhookBody, staleTs, staleSig);
        Assert.Equal(HttpStatusCode.Unauthorized, staleResp.StatusCode);

        // Valid HMAC webhook -> marks RenewalInvoice PAID
        var validSig = ComputeHmac(HmacSha256WebhookVerifier.DefaultDevSigningSecret, nowTs, webhookBody);
        using var okResp = await SendSignedWebhookAsync(client, "card", webhookBody, nowTs, validSig);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var okResult = await okResp.Content.ReadFromJsonAsync<WebhookProcessResultDto>(JsonOptions);
        Assert.NotNull(okResult);
        Assert.False(okResult!.DuplicateIgnored);
        Assert.Equal("CAPTURED", okResult.ResultingStatus);

        var updatedInvoices = await ListInvoicesAsync(client, tenantA, "RENEWAL");
        var settledInvoice = Assert.Single(updatedInvoices, i => i.InvoiceId == renewalInvoice.InvoiceId);
        Assert.Equal("PAID", settledInvoice.Status);

        // Duplicate provider_event_id -> idempotent 200 OK with DuplicateIgnored = true
        using var dupResp = await SendSignedWebhookAsync(client, "card", webhookBody, nowTs, validSig);
        Assert.Equal(HttpStatusCode.OK, dupResp.StatusCode);
        var dupResult = await dupResp.Content.ReadFromJsonAsync<WebhookProcessResultDto>(JsonOptions);
        Assert.NotNull(dupResult);
        Assert.True(dupResult!.DuplicateIgnored);

        // Chargeback webhook -> DISPUTED + CRITICAL CARD_CHARGEBACK ExceptionTicket
        var disputeBody = JsonSerializer.Serialize(new
        {
            event_id = $"evt_disp_{Guid.NewGuid():N}",
            event_type = "charge.dispute.created",
            external_transaction_id = auth.ExternalTransactionId,
            return_or_dispute_code = "fraudulent",
            dispute_fee_minor_units = 1500L,
            detail = "Cardholder disputed renewal charge."
        });
        var disputeSig = ComputeHmac(HmacSha256WebhookVerifier.DefaultDevSigningSecret, nowTs, disputeBody);
        using var dispResp = await SendSignedWebhookAsync(client, "card", disputeBody, nowTs, disputeSig);
        Assert.Equal(HttpStatusCode.OK, dispResp.StatusCode);
        var dispResult = await dispResp.Content.ReadFromJsonAsync<WebhookProcessResultDto>(JsonOptions);
        Assert.Equal("DISPUTED", dispResult!.ResultingStatus);
        Assert.NotNull(dispResult.ExceptionTicketId);

        var tickets = await ListExceptionsAsync(client, tenantA);
        Assert.Contains(tickets, t => t.Id == dispResult.ExceptionTicketId && t.Category == "CARD_CHARGEBACK" && t.Priority == "CRITICAL");
    }

    [Fact]
    public async Task CardRail_Timeout_NeverAutoRetries_AndReconcilesViaReadOnlyInquiry()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var (tenantId, softwareInvoiceId) = await OnboardTenantAsync(client, $"CardTimeout {Guid.NewGuid():N}");
        await SetRailModeAsync(client, "CREDIT_CARD_API", "TIMEOUT");

        var card = await RegisterInstrumentAsync(client, tenantId, new
        {
            instrumentType = "CARD",
            externalToken = $"pm_cc_{Guid.NewGuid():N}"[..20],
            brandOrBank = "MASTERCARD",
            last4 = "5555",
            routingNumber9Digits = (string?)null,
            expMonth = 11,
            expYear = 2029,
            instantVerified = true,
            isDefault = true
        });

        var created = await CreateInstructionAsync(client, tenantId, new
        {
            rail = "CREDIT_CARD_API",
            instrumentId = card.Id,
            renewalOrderId = (Guid?)null,
            invoiceId = softwareInvoiceId,
            invoiceKind = "SOFTWARE",
            secCode = (string?)null,
            amountMinorUnits = 50_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });

        // Golden Rule #3: Immediate response is AWAITING_GATEWAY_CONFIRMATION (never double-charged).
        Assert.Equal("AWAITING_GATEWAY_CONFIRMATION", created.Status);
        Assert.Equal(1, created.AttemptCount);

        // Outbox -> MassTransit CheckPaymentRailStatusConsumer runs read-only InquireStatusAsync -> recovers AUTHORIZED!
        var reconciled = await PollUntilAsync(
            async () => (await ListInstructionsAsync(client, tenantId)).FirstOrDefault(x => x.Id == created.Id),
            x => x?.Status == "AUTHORIZED");

        Assert.NotNull(reconciled);
        Assert.Equal(1, reconciled!.AttemptCount);
        Assert.NotNull(reconciled.ExternalTransactionId);

        var tickets = await ListExceptionsAsync(client, tenantId);
        Assert.Contains(tickets, t => t.Category == "PAYMENT_RAIL_TIMEOUT");
    }

    [Fact]
    public async Task AchRail_MicroDepositVerify_AcceptedThenR29ReturnBlocksInstrument_AndSoftwareInvoiceSettlesViaOutbox()
    {
        await using var factory = fixture.CreateFactory();
        using var client = factory.CreateClient();

        var (tenantA, softwareInvoiceA) = await OnboardTenantAsync(client, $"AchRail A {Guid.NewGuid():N}");
        var (tenantB, _) = await OnboardTenantAsync(client, $"AchRail B {Guid.NewGuid():N}");
        await SetRailModeAsync(client, "ACH_API", "SUCCESS_T1");

        // Register Corporate ACH bank requiring micro-deposits
        var bank = await RegisterInstrumentAsync(client, tenantA, new
        {
            instrumentType = "BANK_ACH",
            externalToken = $"ba_tok_{Guid.NewGuid():N}"[..20],
            brandOrBank = "Silicon Valley Commercial",
            last4 = "6789",
            routingNumber9Digits = "021000021",
            expMonth = (int?)null,
            expYear = (int?)null,
            instantVerified = false,
            isDefault = true
        });
        Assert.Equal("MICRO_DEPOSITS_SENT", bank.VerificationStatus);
        Assert.Equal("0021", bank.RoutingLast4);

        // Cross-tenant isolation: Tenant B cannot verify Tenant A's instrument -> 404
        using var crossVerify = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/payment-instruments/{bank.Id}/verify-microdeposits",
            tenantB,
            "admin-b",
            Roles.CompanyAdmin,
            new { amountAMinorUnits = 32L, amountBMinorUnits = 45L });
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossVerify)).StatusCode);

        // 1 wrong guess + 1 valid reversed-order guess (45, 32) -> VERIFIED
        using var wrongReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/payment-instruments/{bank.Id}/verify-microdeposits",
            tenantA,
            "fin-a",
            Roles.FinanceApprover,
            new { amountAMinorUnits = 10L, amountBMinorUnits = 20L });
        var wrongRes = await (await client.SendAsync(wrongReq)).Content.ReadFromJsonAsync<VerifyMicroDepositsResultDto>(JsonOptions);
        Assert.False(wrongRes!.Verified);
        Assert.Equal(1, wrongRes.FailedVerifyAttempts);

        using var goodReq = CreateJsonRequest(
            HttpMethod.Post,
            $"/api/v1/payment-instruments/{bank.Id}/verify-microdeposits",
            tenantA,
            "fin-a",
            Roles.FinanceApprover,
            new { amountAMinorUnits = 45L, amountBMinorUnits = 32L });
        var goodRes = await (await client.SendAsync(goodReq)).Content.ReadFromJsonAsync<VerifyMicroDepositsResultDto>(JsonOptions);
        Assert.True(goodRes!.Verified);
        Assert.Equal("VERIFIED", goodRes.VerificationStatus);

        // Consumer SEC code PPD must be rejected (400)
        using var badSecReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/payments/instructions",
            tenantA,
            "fin-a",
            Roles.FinanceApprover,
            new
            {
                rail = "ACH_API",
                instrumentId = bank.Id,
                renewalOrderId = (Guid?)null,
                invoiceId = softwareInvoiceA,
                invoiceKind = "SOFTWARE",
                secCode = "PPD",
                amountMinorUnits = 50_000L,
                currency = "USD",
                direction = "INBOUND_COLLECTION",
                autoCapture = false
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badSecReq)).StatusCode);

        // Submit corporate CCD ACH transfer -> ACCEPTED_BY_ODFI (Golden Rule #2: never FINALIZED on submit!)
        var ach1 = await CreateInstructionAsync(client, tenantA, new
        {
            rail = "ACH_API",
            instrumentId = bank.Id,
            renewalOrderId = (Guid?)null,
            invoiceId = softwareInvoiceA,
            invoiceKind = "SOFTWARE",
            secCode = "CCD",
            amountMinorUnits = 50_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });
        Assert.Equal("ACCEPTED_BY_ODFI", ach1.Status);

        // Tenant B sees zero instructions belonging to Tenant A
        var tenantBInstructions = await ListInstructionsAsync(client, tenantB);
        Assert.Empty(tenantBInstructions);

        // Signed ach.transfer.settled webhook -> SETTLED_PROVISIONAL + cross-module InvoiceFundedConsumer marks SoftwareInvoice PAID!
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var settleBody = JsonSerializer.Serialize(new
        {
            event_id = $"evt_ach_settle_{Guid.NewGuid():N}",
            event_type = "ach.transfer.settled",
            external_transaction_id = ach1.ExternalTransactionId
        });
        using var settleResp = await SendSignedWebhookAsync(
            client,
            "ach",
            settleBody,
            ts,
            ComputeHmac(HmacSha256WebhookVerifier.DefaultDevSigningSecret, ts, settleBody));
        Assert.Equal(HttpStatusCode.OK, settleResp.StatusCode);

        var paidSwInvoice = await PollUntilAsync(
            async () => (await ListInvoicesAsync(client, tenantA, "SOFTWARE")).FirstOrDefault(i => i.InvoiceId == softwareInvoiceA),
            i => i?.Status == "PAID");
        Assert.NotNull(paidSwInvoice);

        // Now submit a 2nd ACH transfer and deliver an R29 Return webhook -> DEBIT_FILTER_BLOCKED + CRITICAL ticket + blocks future ACH!
        var ach2 = await CreateInstructionAsync(client, tenantA, new
        {
            rail = "ACH_API",
            instrumentId = bank.Id,
            renewalOrderId = (Guid?)null,
            invoiceId = softwareInvoiceA,
            invoiceKind = "SOFTWARE",
            secCode = "CTX",
            amountMinorUnits = 50_000L,
            currency = "USD",
            direction = "INBOUND_COLLECTION",
            autoCapture = false
        });

        var r29Body = JsonSerializer.Serialize(new
        {
            event_id = $"evt_ach_r29_{Guid.NewGuid():N}",
            event_type = "ach.transfer.returned",
            external_transaction_id = ach2.ExternalTransactionId,
            return_or_dispute_code = "R29",
            detail = "Corporate Customer Advises Not Authorized (Debit Filter)"
        });
        using var r29Resp = await SendSignedWebhookAsync(
            client,
            "ach",
            r29Body,
            ts,
            ComputeHmac(HmacSha256WebhookVerifier.DefaultDevSigningSecret, ts, r29Body));
        Assert.Equal(HttpStatusCode.OK, r29Resp.StatusCode);
        var r29Result = await r29Resp.Content.ReadFromJsonAsync<WebhookProcessResultDto>(JsonOptions);
        Assert.Equal("RETURNED", r29Result!.ResultingStatus);
        Assert.NotNull(r29Result.ExceptionTicketId);

        var tickets = await ListExceptionsAsync(client, tenantA);
        Assert.Contains(tickets, t => t.Id == r29Result.ExceptionTicketId && t.Category == "ACH_DEBIT_FILTER_R29" && t.Priority == "CRITICAL");

        // Instrument is now DEBIT_FILTER_BLOCKED -> attempting another ACH transfer fails with 409 Conflict!
        using var blockedReq = CreateJsonRequest(
            HttpMethod.Post,
            "/api/v1/payments/instructions",
            tenantA,
            "fin-a",
            Roles.FinanceApprover,
            new
            {
                rail = "ACH_API",
                instrumentId = bank.Id,
                renewalOrderId = (Guid?)null,
                invoiceId = softwareInvoiceA,
                invoiceKind = "SOFTWARE",
                secCode = "CCD",
                amountMinorUnits = 50_000L,
                currency = "USD",
                direction = "INBOUND_COLLECTION",
                autoCapture = false
            });
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(blockedReq)).StatusCode);
    }

    private async Task<InvoiceDto> CreateConfirmedRenewalInvoiceAsync(HttpClient client, Guid tenantId)
    {
        using var assetReq = CreateJsonRequest(HttpMethod.Post, "/api/v1/assets", tenantId, "ip-1", Roles.IpManager, new
        {
            assetType = "PATENT",
            jurisdictionCode = "EP",
            title = "Card Funded EP Patent",
            officialNumber = $"EP-{Guid.NewGuid():N}"[..14],
            grantDate = "2025-02-01",
            filingDate = "2022-05-10"
        });
        var assetResp = await client.SendAsync(assetReq);
        assetResp.EnsureSuccessStatusCode();
        var created = await assetResp.Content.ReadFromJsonAsync<CreateAssetResultDto>(JsonOptions);
        var docketId = created!.Asset.DocketEvents.First().Id;

        using var verifyReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/docket-events/{docketId}/verify", tenantId, "ip-1", Roles.IpManager);
        (await client.SendAsync(verifyReq)).EnsureSuccessStatusCode();

        var order = await PollUntilAsync(
            async () =>
            {
                using var listReq = CreateEmptyRequest(HttpMethod.Get, "/api/v1/renewals", tenantId, "ip-1", Roles.IpManager);
                var list = await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<List<RenewalOrderDto>>(JsonOptions);
                return list?.FirstOrDefault(r => r.DocketEventId == docketId);
            },
            o => o is not null);

        using var instReq = CreateJsonRequest(HttpMethod.Post, $"/api/v1/renewals/{order!.Id}/instruct", tenantId, "ip-1", Roles.IpManager, new { decision = "PAY" });
        (await client.SendAsync(instReq)).EnsureSuccessStatusCode();

        using var appReq = CreateEmptyRequest(HttpMethod.Post, $"/api/v1/renewals/{order.Id}/approve", tenantId, "fin-1", Roles.FinanceApprover);
        (await client.SendAsync(appReq)).EnsureSuccessStatusCode();

        var invoice = await PollUntilAsync(
            async () => (await ListInvoicesAsync(client, tenantId, "RENEWAL")).FirstOrDefault(i => i.SubscriptionId == order.Id),
            i => i is not null);
        Assert.NotNull(invoice);
        return invoice!;
    }

    private static async Task<(Guid TenantId, Guid SoftwareInvoiceId)> OnboardTenantAsync(HttpClient client, string legalName)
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
        return (body!.TenantId, body.InitialInvoice.InvoiceId);
    }

    private static async Task<PaymentInstrumentDto> RegisterInstrumentAsync(HttpClient client, Guid tenantId, object payload)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, "/api/v1/payment-instruments", tenantId, "fin-1", Roles.FinanceApprover, payload);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<PaymentInstrumentDto>(JsonOptions))!;
    }

    private static async Task<PaymentInstructionDto> CreateInstructionAsync(HttpClient client, Guid tenantId, object payload)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover, payload);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<PaymentInstructionDto>(JsonOptions))!;
    }

    private static async Task<List<PaymentInstructionDto>> ListInstructionsAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/payments/instructions", tenantId, "fin-1", Roles.FinanceApprover);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<PaymentInstructionDto>>(JsonOptions))!;
    }

    private static async Task<List<InvoiceDto>> ListInvoicesAsync(HttpClient client, Guid tenantId, string type)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, $"/api/v1/invoices?type={type}", tenantId, "fin-1", Roles.FinanceApprover);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<InvoiceDto>>(JsonOptions))!;
    }

    private static async Task<List<ExceptionTicketSummary>> ListExceptionsAsync(HttpClient client, Guid tenantId)
    {
        using var req = CreateEmptyRequest(HttpMethod.Get, "/api/v1/ops/exceptions", tenantId, "ops-1", Roles.PlatformOps);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<ExceptionTicketSummary>>(JsonOptions))!;
    }

    private static async Task SetRailModeAsync(HttpClient client, string rail, string mode)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, $"/api/v1/mocks/rails/{rail}/mode", null, "ops-1", Roles.PlatformOps, new { mode });
        (await client.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private static async Task SetPtoModeAsync(HttpClient client, string channel, string mode)
    {
        using var req = CreateJsonRequest(HttpMethod.Post, $"/api/v1/mocks/pto/{channel}/mode", null, "ops-1", Roles.PlatformOps, new { mode });
        (await client.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private static Task<HttpResponseMessage> SendSignedWebhookAsync(
        HttpClient client,
        string provider,
        string rawBody,
        long timestamp,
        string signature)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/payments/{provider}")
        {
            Content = new StringContent(rawBody, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PaymentRailEndpoints.WebhookTimestampHeader, timestamp.ToString());
        req.Headers.Add(PaymentRailEndpoints.WebhookSignatureHeader, signature);
        return client.SendAsync(req);
    }

    private static string ComputeHmac(string secret, long timestamp, string rawBody)
    {
        var signed = Encoding.UTF8.GetBytes($"{timestamp}.{rawBody}");
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
        return $"v1={Convert.ToHexStringLower(mac)}";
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

    private static async Task<T?> PollUntilAsync<T>(Func<Task<T?>> fetch, Func<T?, bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        T? latest = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            latest = await fetch();
            if (predicate(latest))
            {
                return latest;
            }

            await Task.Delay(200);
        }

        return latest;
    }
}
