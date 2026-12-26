# 02 — API & Domain Cookbook (`BR-01` – `BR-09` + Slices 5–8 Treasury & Reconciliation)

Copy-paste `curl` recipes, sample JSON payloads, domain rules, Mock PTO failure-mode triggers, Slice 5 Card/ACH REST + HMAC-SHA256 webhooks, Slice 6 NACHA/Virtual Card SFTP batches, Slice 7 Positive Pay controls, and Slice 8 ANSI BAI2 3-way cash reconciliation matching the exact Minimal API endpoints in `backend/src/Host.Api/Endpoints/`.

---

## 1. Required Request Headers & Error Format

Every `/api/v1/*` request passes through `RequestContextMiddleware` (`backend/src/Host.Api/Middleware/RequestContextMiddleware.cs`):

| Header | Format | Required On | Notes |
| :--- | :--- | :--- | :--- |
| `X-Actor-Id` | Non-empty string (e.g., `ip-mgr-1`) | All `/api/*` routes except `/api/v1/webhooks/*` | Recorded in `ops.audit_entries.actor_id` |
| `X-Role` | `SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS` (or alias `OPS_ADMIN`) | All `/api/*` routes except `/api/v1/webhooks/*` | `OPS_ADMIN` is normalized to `PLATFORM_OPS` |
| `X-Tenant-Id` | Non-empty UUID | All tenant-scoped routes (everything except `POST /api/v1/tenants`, `/api/v1/mocks/*`, and `/api/v1/webhooks/*`) | Enforced by handlers, explicit repository `Where`, and EF Core `HasQueryFilter` |
| `X-Gateway-Timestamp` & `X-Gateway-Signature` | Unix epoch seconds & `v1=<64-hex>` HMAC-SHA256 | `POST /api/v1/webhooks/payments/{provider}` | Verified in constant time (`±300s` replay window) by `HmacSha256WebhookVerifier` |
| `X-Correlation-Id` | Optional string | Optional | Auto-generated UUIDv7 if omitted; echoed on response |

All domain and validation errors are serialized by `ExceptionHandlingMiddleware` as RFC 7807 `application/problem+json` with a machine-readable `code` extension:

```json
{
  "title": "FINANCE_APPROVAL_PRECONDITION_FAILED",
  "status": 409,
  "detail": "Order must be in 'INSTRUCTED_PAY' before Finance approval. Current state: 'ESTIMATED'.",
  "instance": "/api/v1/renewals/019c0000-0000-7000-8000-000000000001/approve",
  "code": "FINANCE_APPROVAL_PRECONDITION_FAILED"
}
```

---

## 2. End-to-End Domain & Messaging Sequence

```mermaid
sequenceDiagram
    actor SYS as SYSTEM
    actor IPM as IP_MANAGER
    actor FIN as FINANCE_APPROVER
    participant API as Host.Api + MediatR
    participant PG as PostgreSQL 16 (tenancy / docketing / payments / ops)
    participant RELAY as OutboxRelayWorker + MassTransit
    participant PTO as IPtoPaymentGateway (API_REST / BULK_CSV / LOCAL_AGENT)
    participant BLOB as Azurite / Azure Blob (ip-documents)

    SYS->>API: POST /api/v1/tenants
    API->>PG: Commit Tenant + Subscription ($500) + SoftwareInvoice + Outbox + Audit
    IPM->>API: POST /api/v1/assets + POST /api/v1/documents (Grant PDF)
    API->>BLOB: Store tenants/{tenantId}/asset/{docId}.pdf (SHA-256)
    API->>PG: Commit IpAsset + UNVERIFIED DocketEvents + DocumentAttachment
    IPM->>API: POST /api/v1/docket-events/{id}/verify
    API->>PG: Commit VERIFIED + DocketEventVerifiedIntegrationEvent + Audit
    RELAY->>API: DocketEventVerifiedConsumer -> CreateRenewalOrderFromDocketCommand
    API->>PG: Commit ESTIMATED RenewalOrder (FeeScheduleCalculator quote)
    IPM->>API: POST /api/v1/renewals/{id}/instruct {"decision":"PAY"}
    FIN->>API: POST /api/v1/renewals/{id}/approve
    API->>PG: Commit APPROVED + RenewalApprovedIntegrationEvent + Audit
    RELAY->>PTO: RenewalApprovedConsumer (queue: renewals-dispatch) -> SubmitPaymentAsync
    PTO-->>API: Official Receipt PDF + ExternalRef
    API->>BLOB: Store Receipt PDF (ownerType: PTO_TRANSACTION)
    API->>PG: ReconcileReceiptCommand -> CONFIRMED_PAID + RenewalInvoice + RenewalConfirmedIntegrationEvent
    RELAY->>PG: RenewalConfirmedConsumer -> RollOverDocketCommand (next UNVERIFIED DocketEvent)
```

---

## 3. Copy-Paste `curl` Cookbook

Export the local base URL first:

```bash
export API="http://localhost:5080"
```

### Recipe 1: Onboard a Legal Entity (`BR-01` — `TenancyEndpoints.cs`)

Requires `X-Role: SYSTEM`. Activates the \$500.00/month Standard Plan (`50000` minor units `USD`) and issues the initial `SOFTWARE` invoice atomically.

```bash
curl -s -X POST "$API/api/v1/tenants" \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: system-bootstrap" \
  -H "X-Role: SYSTEM" \
  -d '{
    "legalName": "Acme Robotics Inc.",
    "adminFullName": "Ada Lovelace",
    "billingEmail": "billing@acmerobotics.com",
    "countryCode": "US",
    "paymentMethodBrand": "VISA",
    "paymentMethodLast4": "4242",
    "paymentMethodToken": "tok_mock_acme_visa"
  }' | jq .
```

Sample `201 Created` response (`OnboardTenantResultDto`):

```json
{
  "tenantId": "019400a1-7c20-7000-9000-112233445566",
  "legalName": "Acme Robotics Inc.",
  "adminFullName": "Ada Lovelace",
  "billingEmail": "billing@acmerobotics.com",
  "countryCode": "US",
  "subscriptionId": "019400a1-7c21-7000-9000-112233445577",
  "planTier": "STANDARD",
  "subscriptionStatus": "ACTIVE",
  "monthlyAmountMinorUnits": 50000,
  "currency": "USD",
  "periodStart": "2026-12-25",
  "periodEnd": "2027-01-25",
  "paymentMethodBrand": "VISA",
  "paymentMethodLast4": "4242",
  "initialInvoice": {
    "invoiceId": "019400a1-7c22-7000-9000-112233445588",
    "tenantId": "019400a1-7c20-7000-9000-112233445566",
    "subscriptionId": "019400a1-7c21-7000-9000-112233445577",
    "invoiceNumber": "INV-SW-202612-A1B2C3D4",
    "invoiceType": "SOFTWARE",
    "status": "ISSUED",
    "totalAmountMinorUnits": 50000,
    "currency": "USD",
    "lineItems": [
      {
        "category": "SUBSCRIPTION",
        "description": "Standard Plan Monthly Software Subscription",
        "quantity": 1,
        "unitAmountMinorUnits": 50000,
        "lineTotalMinorUnits": 50000,
        "currency": "USD"
      }
    ]
  }
}
```

Save the returned `tenantId` for all subsequent requests:

```bash
export TENANT_ID="<paste-tenantId-here>"
```

---

### Recipe 2: Create Patents & Trademarks (`BR-02` — `DocketingEndpoints.cs`)

Requires `X-Role: IP_MANAGER`. `DeterministicDeadlineCalculator` generates `UNVERIFIED` `DocketEvent` rows with weekend rollover (Saturday → Monday, Sunday → Monday):

- **U.S. Patent (`US`)**: `US-3.5YR`, `US-7.5YR`, `US-11.5YR` from `grantDate` (`US-PAT-MAINT-V1`) → routed to `BULK_CSV`.
- **European Patent (`EP`)**: Next upcoming annual window `EP-YR-03`..`EP-YR-20` anchored to `filingDate ?? grantDate` (`EP-PAT-ANNUAL-V1`) → routed to `API_REST`.
- **Foreign Patent (e.g., `JP`)**: Next annual window `JP-ANN-XX` (`GENERIC-PAT-ANNUAL-V1`) → routed to `LOCAL_AGENT`.
- **Trademark (`TRADEMARK`)**: 10-year window `TM-10YR` from `grantDate` (`TM-RENEWAL-V1`).

```bash
# Create an EP Patent (routes renewals to API_REST MockApiPtoAdapter)
curl -s -X POST "$API/api/v1/assets" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" \
  -d '{
    "assetType": "PATENT",
    "jurisdictionCode": "EP",
    "title": "Precision Cryogenic Actuator",
    "officialNumber": "EP4001234",
    "grantDate": "2025-02-01",
    "filingDate": "2022-05-10"
  }' | jq .

# List all tenant assets with nested docketEvents and documents
curl -s "$API/api/v1/assets" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" | jq .
```

---

### Recipe 3: Upload & Download PDF Attachments (`BR-09` — `DocketingEndpoints.cs`)

`UploadDocumentCommandHandler` validates `Content-Type: application/pdf`, checks `%PDF-` magic header bytes, caps size at `20 MB`, computes a lowercase 64-char SHA-256 hex digest, and uploads to `tenants/{tenantId}/{ownerType}/{documentId}.pdf`.

```bash
export ASSET_ID="<paste-asset-id>"

# Create a minimal valid sample PDF and upload it
printf '%%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%%%EOF\n' > /tmp/grant.pdf

curl -s -X POST "$API/api/v1/documents" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" \
  -F "ownerType=ASSET" \
  -F "ownerId=$ASSET_ID" \
  -F "file=@/tmp/grant.pdf;type=application/pdf" | jq .
```

Download the PDF (returns `404 Not Found` if requested with another tenant's `X-Tenant-Id`):

```bash
export DOC_ID="<paste-document-id>"

curl -i "$API/api/v1/documents/$DOC_ID/download" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -o /tmp/downloaded-grant.pdf
```

Response headers include `X-Content-Type-Options: nosniff` and `X-Document-Sha256`.

---

### Recipe 4: Verify a Docket Deadline (`BR-02` — `DocketingEndpoints.cs`)

Strictly restricted to `X-Role: IP_MANAGER` (`403` for other roles, `409` if already verified). Commits `VERIFIED` + `ops.audit_entries` (`DOCKET_EVENT_VERIFIED`) + `docketing.outbox_messages` (`DocketEventVerifiedIntegrationEvent`) in one PostgreSQL transaction.

```bash
export DOCKET_EVENT_ID="<paste-docket-event-id>"

curl -s -X POST "$API/api/v1/docket-events/$DOCKET_EVENT_ID/verify" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" | jq .
```

---

### Recipe 5: List Quotes, Instruct `PAY`/`LAPSE` & Finance Approve (`BR-03`, `BR-04`, `BR-06`)

`DocketEventVerifiedConsumer` automatically creates an `ESTIMATED` `RenewalOrder` using `FeeScheduleCalculator`:

| Asset / Jurisdiction | Channel | Official PTO Fee | Local Agent Fee | Platform Service Fee | Total Quote |
| :--- | :--- | ---: | ---: | ---: | ---: |
| US Patent `US-3.5YR` | `BULK_CSV` | \$2,000.00 (`200000`) | \$0.00 (`0`) | \$150.00 (`15000`) | \$2,150.00 (`215000`) |
| US Patent `US-7.5YR` | `BULK_CSV` | \$3,760.00 (`376000`) | \$0.00 (`0`) | \$150.00 (`15000`) | \$3,910.00 (`391000`) |
| US Patent `US-11.5YR` | `BULK_CSV` | \$7,700.00 (`770000`) | \$0.00 (`0`) | \$150.00 (`15000`) | \$7,850.00 (`785000`) |
| EP / GB / DE Patent | `API_REST` | \$1,200.00 (`120000`) | \$0.00 (`0`) | \$150.00 (`15000`) | \$1,350.00 (`135000`) |
| Foreign Patent (`JP`, etc.) | `LOCAL_AGENT` | \$950.00 (`95000`) | \$150.00 (`15000`) | \$150.00 (`15000`) | \$1,250.00 (`125000`) |
| Trademark (`TM-10YR`) | By jurisdiction | \$525.00 (`52500`) | \$0 or \$150 | \$150.00 (`15000`) | \$675 or \$825 |

```bash
# 1. List Renewal Orders
curl -s "$API/api/v1/renewals" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" | jq .

export ORDER_ID="<paste-renewal-order-id>"

# 2. IP Manager records PAY (or LAPSE)
curl -s -X POST "$API/api/v1/renewals/$ORDER_ID/instruct" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ip-mgr-1" \
  -H "X-Role: IP_MANAGER" \
  -d '{"decision": "PAY"}' | jq .

# 3. Finance Approver signs off (Golden Rule #1 — 409 if not INSTRUCTED_PAY, 403 if not FINANCE_APPROVER)
curl -s -X POST "$API/api/v1/renewals/$ORDER_ID/approve" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" | jq .
```

For `BULK_CSV` (`US`) orders, flush all `APPROVED` orders into a single CSV uploaded via `SSH.NET` to `ip-platform-sftp:/upload`:

```bash
curl -s -X POST "$API/api/v1/renewals/bulk/dispatch" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" | jq .
```

---

### Recipe 6: Query Separated Software & Renewal Invoices (`BR-08`)

`GET /api/v1/invoices` (allowed roles: `COMPANY_ADMIN`, `FINANCE_APPROVER`) merges `Tenancy` (`SOFTWARE`) and `Payments` (`RENEWAL`) invoices at the `Host.Api` composition root while keeping pass-through government/agent fees strictly separated from platform revenue:

```bash
# Filter by ?type=SOFTWARE or ?type=RENEWAL (or omit for all)
curl -s "$API/api/v1/invoices?type=RENEWAL" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" | jq .
```

Sample `RENEWAL` invoice (`InvoiceDto`):

```json
[
  {
    "invoiceId": "019400b2-1111-7000-8000-abcdef123456",
    "tenantId": "019400a1-7c20-7000-9000-112233445566",
    "subscriptionId": "019400a9-2222-7000-8000-fedcba654321",
    "invoiceNumber": "INV-RNW-202612-ABCDEF123456",
    "invoiceType": "RENEWAL",
    "status": "ISSUED",
    "totalAmountMinorUnits": 135000,
    "currency": "USD",
    "lineItems": [
      {
        "category": "PASS_THROUGH_PTO_FEE",
        "description": "Official EP PTO Renewal Fee (EP-YR-05)",
        "quantity": 1,
        "unitAmountMinorUnits": 120000,
        "lineTotalMinorUnits": 120000,
        "currency": "USD"
      },
      {
        "category": "PLATFORM_SERVICE_FEE",
        "description": "IP Renewal Platform Service Fee (EP-YR-05)",
        "quantity": 1,
        "unitAmountMinorUnits": 15000,
        "lineTotalMinorUnits": 15000,
        "currency": "USD"
      }
    ]
  }
]
```

---

## 4. Triggering Mock PTO Failure Modes & Resolving Ops Exceptions (`BR-05`, `BR-07`)

Inspect or toggle `InMemoryMockPtoModeStore` (`PLATFORM_OPS` or `SYSTEM`):

```bash
# Inspect active modes for all 3 channels
curl -s "$API/api/v1/mocks/pto/modes" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" | jq .
```

| Channel (`Adapter`) | Supported `mode` Values | System Behavior & Golden Rule Verified |
| :--- | :--- | :--- |
| `API_REST` (`MockApiPtoAdapter`) | `SUCCESS`, `TIMEOUT`, `HTTP_500` | **`TIMEOUT`** throws `TimeoutException` after submission → order stays `AWAITING_CONFIRMATION` (never `CONFIRMED_PAID`), enqueues read-only `CheckPtoStatusIntegrationEvent` (**never auto-retries payment**), and opens a `PAYMENT_TIMEOUT` ticket in `ops.exception_tickets`. **`HTTP_500`** routes to `EXCEPTION` (`HTTP_ERROR`). |
| `BULK_CSV` (`MockBulkPtoAdapter`) | `SUCCESS`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL` | Uploads `USPTO-<timestamp>-<id>.csv` to SFTP `/upload`. **`PARTIAL_FAIL`** confirms items `1..N-1` (`CONFIRMED_PAID`) and isolates item `N` to `EXCEPTION` (`PARTIAL_BATCH_FAILURE`). **`INSUFFICIENT_FUNDS`** flags all batch items with `INSUFFICIENT_FUNDS`. |
| `LOCAL_AGENT` (`MockAgentPtoAdapter`) | `SUCCESS`, `FEE_VARIANCE` | **`FEE_VARIANCE`** simulates a `+$120.00` (`+12000` minor units) FX increase exceeding the `\$25.00` (`2500` minor units) tolerance in `FeeScheduleCalculator` → transitions to `EXCEPTION` (`FEE_VARIANCE`). |

### Toggle a Failure Mode & Resolve the Resulting Ops Ticket

```bash
# 1. Switch LOCAL_AGENT to FEE_VARIANCE (then create/verify/instruct/approve a JP patent)
curl -s -X POST "$API/api/v1/mocks/pto/LOCAL_AGENT/mode" \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d '{"mode": "FEE_VARIANCE"}' | jq .

# 2. List open exception tickets (sorted by SlaPriority CRITICAL -> LOW, then DueDate)
curl -s "$API/api/v1/ops/exceptions?status=OPEN" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" | jq .

export TICKET_ID="<paste-exception-ticket-id>"

# 3A. Resolve FEE_VARIANCE by approving the actual pass-through fee
curl -s -X POST "$API/api/v1/ops/exceptions/$TICKET_ID/resolve" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d '{
    "action": "APPROVE_FEE_VARIANCE",
    "externalReceiptReference": "JP-FX-APPROVED-001",
    "notes": "Verified JPY/USD spot rate with Tokyo local agent."
  }' | jq .

# 3B. Or resolve via MANUAL_RECEIPT (after uploading a PDF with ownerType=PTO_TRANSACTION)
#     or CONTROLLED_RETRY (after restoring mock mode to SUCCESS; mints {orderId}:{attempt+1})
curl -s -X POST "$API/api/v1/ops/exceptions/$TICKET_ID/resolve" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-admin-1" \
  -H "X-Role: OPS_ADMIN" \
  -d '{
    "action": "CONTROLLED_RETRY",
    "notes": "Gateway recovered; dispatching controlled retry with incremented IdempotencyKey."
  }' | jq .
```

---

## 5. Slice 5 Cookbook: Tokenized Credit Card, Corporate ACH (`CCD`/`CTX`) & HMAC-SHA256 Webhooks (`PaymentRailEndpoints.cs`)

### Recipe 7: Register Tokenized Card & ACH Bank Instruments (PCI-DSS SAQ-A)

Raw 13–19 digit card numbers are rejected with `400 RAW_PAN_FORBIDDEN`; ACH routing numbers are validated with the 9-digit ABA mod-10 checksum and stored only as `routingLast4`.

```bash
# Register a tokenized Credit Card (pm_cc_*)
curl -s -X POST "$API/api/v1/payment-instruments" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{
    "instrumentType": "CARD",
    "externalToken": "pm_cc_acme_corp_visa01",
    "brandOrBank": "VISA",
    "last4": "4242",
    "expMonth": 12,
    "expYear": 2029,
    "instantVerified": true,
    "isDefault": true
  }' | jq .

# Register a Corporate ACH Bank account requiring micro-deposit verification (default dev deposits: 32c & 45c)
curl -s -X POST "$API/api/v1/payment-instruments" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{
    "instrumentType": "BANK_ACH",
    "externalToken": "ba_tok_acme_treasury01",
    "brandOrBank": "Silicon Valley Commercial",
    "last4": "6789",
    "routingNumber9Digits": "021000021",
    "instantVerified": false,
    "isDefault": true
  }' | jq .

export ACH_INSTRUMENT_ID="<paste-bank-instrument-id>"

# Verify the two sub-$1.00 micro-deposits (order-independent; 3 failed attempts lock permanently)
curl -s -X POST "$API/api/v1/payment-instruments/$ACH_INSTRUMENT_ID/verify-microdeposits" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{"amountAMinorUnits": 45, "amountBMinorUnits": 32}' | jq .
```

### Recipe 8: Execute Card Auth/Capture & Corporate ACH (`CCD`/`CTX`) Funding

```bash
export INVOICE_ID="<paste-invoice-id>"

# 1. Initiate a B2B Corporate ACH (CCD) transfer (consumer PPD/WEB rejected with 400)
#    Golden Rule #2: transitions to ACCEPTED_BY_ODFI (never FINALIZED on submission)
curl -s -X POST "$API/api/v1/payments/instructions" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d "{
    \"rail\": \"ACH_API\",
    \"instrumentId\": \"$ACH_INSTRUMENT_ID\",
    \"invoiceId\": \"$INVOICE_ID\",
    \"invoiceKind\": \"SOFTWARE\",
    \"secCode\": \"CCD\",
    \"amountMinorUnits\": 50000,
    \"currency\": \"USD\",
    \"direction\": \"INBOUND_COLLECTION\",
    \"autoCapture\": false
  }" | jq .

# 2. For Credit Card (autoCapture: false -> AUTHORIZED), explicitly capture the hold:
export CARD_INSTRUCTION_ID="<paste-card-instruction-id>"
curl -s -X POST "$API/api/v1/payments/instructions/$CARD_INSTRUCTION_ID/capture" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" | jq .
```

### Recipe 9: Send a Real HMAC-SHA256 Signed Webhook (`±300s` Replay Window)

Public endpoint `/api/v1/webhooks/payments/{provider}` verifies `HMACSHA256(secret, "{timestamp}.{rawBody}")` using constant-time comparison and deduplicates `event_id` in `payments.inbound_webhook_events`:

```bash
export EXT_TX_ID="<paste-externalTransactionId>"
export SECRET="ip-platform-dev-webhook-hmac-secret-v1"
export TS="$(date +%s)"
export BODY="{\"event_id\":\"evt_ach_$(date +%s)\",\"event_type\":\"ach.transfer.returned\",\"external_transaction_id\":\"$EXT_TX_ID\",\"return_or_dispute_code\":\"R29\",\"detail\":\"Corporate Customer Advises Not Authorized\"}"
export SIG="v1=$(printf '%s.%s' "$TS" "$BODY" | openssl dgst -sha256 -hmac "$SECRET" | awk '{print $NF}')"

curl -s -X POST "$API/api/v1/webhooks/payments/ach" \
  -H "Content-Type: application/json" \
  -H "X-Gateway-Timestamp: $TS" \
  -H "X-Gateway-Signature: $SIG" \
  -d "$BODY" | jq .
```

### Recipe 10: Toggle Mock Card / ACH Rail Failure Modes (`PLATFORM_OPS`)

Supported modes:
- `CREDIT_CARD_API`: `SUCCESS`, `SOFT_DECLINE`, `HARD_DECLINE`, `TIMEOUT`, `CHARGEBACK`
- `ACH_API`: `SUCCESS_T1`, `TIMEOUT`, `RETURN_R01`, `RETURN_R02`, `RETURN_R29`, `NOC_C01`

```bash
# Switch CREDIT_CARD_API to TIMEOUT (Golden Rule #3: holds in AWAITING_GATEWAY_CONFIRMATION + read-only inquiry)
curl -s -X POST "$API/api/v1/mocks/rails/CREDIT_CARD_API/mode" \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d '{"mode": "TIMEOUT"}' | jq .
```

---

## 6. Slice 6 Cookbook: NACHA (`CCD`/`CTX`) & Virtual Card PGP SFTP Batches (`DisbursementBatchEndpoints.cs`)

`NachaFileGenerator` emits strict 94-character ASCII records (`1`/`5`/`6`/`7`/`8`/`9`, block-10 `9999...` padding, and rightmost-10-digit Entry Hash), encrypts & signs via `BouncyCastle` OpenPGP (`PgpCryptoService`), and uploads atomically (`.part` rename + `.sha256` sidecar) to `atmoz/sftp:/upload/outbound/*`.

### Recipe 11: Generate & Upload NACHA (`CCD`/`CTX`) and Virtual Card SFTP Batches

```bash
# 1. Generate and upload a 94-char NACHA ACH batch (CCD or CTX)
curl -s -X POST "$API/api/v1/disbursements/nacha/generate" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{
    "secCode": "CTX",
    "entries": [
      {
        "paymentInstructionId": "019c0000-0000-7000-8000-000000000101",
        "receivingDfiRouting": "021000021",
        "receivingAccountNumber": "1234567890",
        "receivingCompanyName": "USPTO DEPOSIT ACCOUNT",
        "amountMinorUnits": 215000,
        "addendaLines": [
          "ISA*00*          *00*          *ZZ*IPPLATFORM     *ZZ*USPTO",
          "RMR*IV*US-3.5YR-001**2150.00"
        ]
      }
    ]
  }' | jq .

# 2. Generate and upload a Commercial Virtual Card batch (H/D/T + PGP)
curl -s -X POST "$API/api/v1/disbursements/virtual-card/generate" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{
    "entries": [
      {
        "paymentInstructionId": "019c0000-0000-7000-8000-000000000102",
        "vendorName": "EUROPEAN PATENT OFFICE",
        "exactAmountMinorUnits": 135000,
        "currency": "USD",
        "mcc": "9399"
      }
    ]
  }' | jq .

# 3. List all disbursement batches for the tenant
curl -s "$API/api/v1/disbursements/batches" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" | jq .
```

### Recipe 12: Ingest Bank Functional ACK, NACHA Return, or Virtual Card Settlement

```bash
export BATCH_ID="<paste-disbursement-batch-id>"

# Ingest bank Functional ACK (ACCEPTED or REJECTED -> opens NACHA_SYNTAX_REJECT ticket)
curl -s -X POST "$API/api/v1/disbursements/ingest-ack" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d "{\"batchId\": \"$BATCH_ID\", \"status\": \"ACCEPTED\", \"bankAckReference\": \"ACK-20261229-001\"}" | jq .

# Ingest NACHA Return File (e.g., R29 Corporate Customer Advises Not Authorized)
curl -s -X POST "$API/api/v1/disbursements/ingest-returns" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d "{\"batchId\": \"$BATCH_ID\", \"traceNumber\": \"021000020000001\", \"returnCode\": \"R29\", \"reason\": \"Corporate debit filter reject\"}" | jq .
```

---

## 7. Slice 7 Cookbook: Positive Pay Controls & Fail-Closed Cutoff (`PositivePayEndpoints.cs`)

Positive Pay enforces dual-control authorization (`PAY` overrides require `FINANCE_APPROVER` and **reject** the same actor who created/ingested the exception with `409 SEPARATION_OF_DUTIES_VIOLATION`) and fail-closed auto-`RETURN` at `T-15m` before bank cutoff.

### Recipe 13: Transmit Issue File, Ingest Exception, Decide (`PAY`/`RETURN`) & Enforce Cutoff

```bash
# 1. Transmit Positive Pay issue authorization batch (CHECK or ACH_DEBIT_RULE)
curl -s -X POST "$API/api/v1/controls/positive-pay/issues/transmit" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{
    "items": [
      {
        "instrumentKind": "CHECK",
        "referenceNumber": "CHK-004912",
        "payeeOrOriginator": "USPTO DIRECTOR",
        "authorizedAmountMinorUnits": 215000,
        "currency": "USD",
        "issueDate": "2026-12-28"
      }
    ]
  }' | jq .

# 2. Ingest an inbound bank Positive Pay exception (CHECK_AMOUNT_MISMATCH / UNAUTHORIZED_ACH_DEBIT)
curl -s -X POST "$API/api/v1/controls/positive-pay/exceptions/ingest" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d '{
    "exceptions": [
      {
        "instrumentKind": "CHECK",
        "presentedReference": "CHK-004912",
        "presentedPayeeOrOriginator": "USPTO DIRECTOR",
        "presentedAmountMinorUnits": 295000,
        "currency": "USD",
        "reasonCode": "CHECK_AMOUNT_MISMATCH",
        "cutoffAtUtc": "2026-12-29T19:00:00Z"
      }
    ]
  }' | jq .

export PP_EX_ID="<paste-positive-pay-exception-id>"

# 3. Record a dual-control decision (PAY requires FINANCE_APPROVER != ingestor; RETURN allowed by OPS/FINANCE)
curl -s -X POST "$API/api/v1/controls/positive-pay/exceptions/$PP_EX_ID/decide" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-approver-2" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{"decision": "RETURN", "rationale": "Presented check amount altered from $2,150.00 to $2,950.00."}' | jq .

# 4. Run fail-closed T-15m cutoff sweeper (auto-RETURNs any undecided exception within 15 min of bank cutoff)
curl -s -X POST "$API/api/v1/controls/positive-pay/enforce-cutoff" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: system-sweeper" \
  -H "X-Role: PLATFORM_OPS" | jq .
```

---

## 8. Slice 8 Cookbook: ANSI BAI2 Ingestion & 3-Way Cash Reconciliation (`Bai2ReconciliationEndpoints.cs`)

`AnsiBai2StatementParser` validates `Opening(010) + Credits(100) - Debits(400) == Closing(015)` plus exact `49`/`98`/`99` control totals (rejecting tampering with `422 BAI2_CONTROL_TOTAL_MISMATCH`), then runs the deterministic 4-pass matcher (`ThreeWayCashReconciliationEngine`) to upgrade `RenewalOrder` from `RECEIPT_VERIFIED_AWAITING_BAI2` → `CASH_RECONCILED` (booking `<= \$25.00` FX/bank-fee differences to `VarianceJournalLine` and routing unmatched items to `SuspenseLedgerEntry`).

### Recipe 14: Drop & Ingest a BAI2 Bank Statement, Inspect Summary & Resolve Suspense

```bash
# 1. Drop PGP-encrypted BAI2 file onto SFTP and run 3-way reconciliation
curl -s -X POST "$API/api/v1/mocks/bai2/drop-and-ingest" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: ops-1" \
  -H "X-Role: PLATFORM_OPS" \
  -d '{
    "rawBai2Content": "01,021000021,IPPLATFORMSVC,261229,0600,BAI2DEMO0001,80,1,2/\n02,IPPLATFORMSVC,021000021,1,261228,2359,USD,2/\n03,440099887766,USD,010,10000000,,,015,9998500,,,100,0,0,,400,1500,1,/\n16,699,1500,0,BKREF01,NONEREF,MONTHLY ACCOUNT ANALYSIS CHARGE/\n49,20001500,3/\n98,20001500,1,5/\n99,20001500,1,7/"
  }' | jq .

# 2. Inspect 3-way cash reconciliation KPIs
curl -s "$API/api/v1/ops/reconciliation/summary" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" | jq .

# 3. List open Suspense Ledger entries and resolve an unexplained bank fee
curl -s "$API/api/v1/ops/reconciliation/suspense" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" | jq .

export SUSPENSE_ID="<paste-suspense-entry-id>"
curl -s -X POST "$API/api/v1/ops/reconciliation/suspense/$SUSPENSE_ID/resolve" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: $TENANT_ID" \
  -H "X-Actor-Id: fin-1" \
  -H "X-Role: FINANCE_APPROVER" \
  -d '{"resolutionStatus": "ALLOCATED", "notes": "Booked to GL 6410 Bank Analysis Fees."}' | jq .
```
