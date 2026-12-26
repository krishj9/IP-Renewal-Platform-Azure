# 01 — Developer Quickstart Guide

Everything you need to go from a fresh clone of the **IP & Trademark Management MVP** to a running local stack (`.NET 11` Modular Monolith + `Angular 22` SPA + PostgreSQL 16 + RabbitMQ + Azurite + Mock SFTP) and passing 137-test verification suite.

---

## 1. Prerequisites

| Tool | Required Version | Verification Command |
| :--- | :--- | :--- |
| **.NET SDK** | `11.0.x` (pinned via `backend/Directory.Build.props` to `net11.0`) | `dotnet --version` |
| **Node.js & npm** | Node `22+` / npm `11+` | `node --version && npm --version` |
| **Docker & Compose** | Docker Engine `24+` with `docker compose` v2 | `docker --version && docker compose version` |

> [!TIP]
> `backend/dotnet-tools.json` pins a local manifest for `dotnet-ef` (`11.0.1`), so you never need a global `dotnet-ef` installation. Run `cd backend && dotnet tool restore` if executing `dotnet tool run dotnet-ef` commands directly.

---

## 2. Local System Topology

```mermaid
flowchart LR
    subgraph Browser["Developer Browser"]
        SPA["Angular 22 SPA (localhost:4200)"]
        DEV["DevRoleSwitcherComponent (X-Tenant-Id, X-Actor-Id, X-Role)"]
    end

    subgraph Host["Local Host Process (.NET 11)"]
        API["IpPlatform.Host.Api (localhost:5080)"]
        WORKER["OutboxRelayWorker (250ms poll)"]
    end

    subgraph Docker["Docker Compose (infra/docker-compose.yml)"]
        PG[("ip-platform-postgres (5432) schemas: ops, tenancy, docketing, payments")]
        RMQ[("ip-platform-rabbitmq (5672 AMQP / 15672 UI)")]
        AZ[("ip-platform-azurite (10000 Blob: ip-documents)")]
        SFTP[("ip-platform-sftp (2222 /upload)")]
    end

    DEV --> SPA
    SPA -->|"HTTP + Tenant Headers"| API
    API --> PG
    API --> AZ
    API --> SFTP
    WORKER --> PG
    WORKER <-->|"MassTransit"| RMQ
    API <-->|"MassTransit Consumers"| RMQ
```

---

## 3. Step-by-Step Local Startup

### Step 1: Boot Local Infrastructure (`infra/docker-compose.yml`)

From the repository root:

```bash
docker compose -f infra/docker-compose.yml up -d
docker compose -f infra/docker-compose.yml ps
```

Optional overrides can be placed in `infra/.env` (modeled on `infra/.env.example`):

| Container | Image | Host Ports | Default Local Credentials | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| `ip-platform-postgres` | `postgres:16-alpine` | `5432` | DB `ip_platform`, user `ip_user`, pass `ip_local_dev_password` | Single DB with 4 isolated schemas (`ops`, `tenancy`, `docketing`, `payments`) |
| `ip-platform-rabbitmq` | `rabbitmq:3-management-alpine` | `5672` (AMQP), `15672` (Management UI) | `guest` / `guest` | MassTransit transport (`renewals-dispatch`, `docket-event-verified`, `check-pto-status`, `renewal-confirmed`, `check-payment-rail-status`, `invoice-funded`) |
| `ip-platform-azurite` | `mcr.microsoft.com/azure-storage/azurite:latest` | `10000` (Blob), `10001` (Queue), `10002` (Table) | `UseDevelopmentStorage=true` | Local Azure Blob Storage emulator storing Grant & Receipt PDFs in `ip-documents` |
| `ip-platform-sftp` | `atmoz/sftp:latest` | `2222` | `pto_bulk` / `pto_local_pass` (dir `/upload`) | Mock SFTP server for USPTO Bulk CSV, PGP-encrypted NACHA (`CCD`/`CTX`) & Virtual Card batches, Positive Pay issue/decision/exception files, and ANSI BAI2 bank statements |

---

### Step 2: Run EF Core 11 Migrations & Start `.NET 11` API

In `Development` mode, `backend/src/Host.Api/appsettings.Development.json` sets `"Database:ApplyMigrationsOnStartup": true`. On startup, `Program.cs` automatically migrates all four `DbContext` schemas in order:

1. `OpsAuditDbContext` (`ops` schema — `20261225172118_InitialOpsAudit`, `20261225193308_AddExceptionTickets`)
2. `TenancyDbContext` (`tenancy` schema — `20261225172119_InitialTenancy`)
3. `DocketingDbContext` (`docketing` schema — `20261225191349_InitialDocketing`)
4. `PaymentsDbContext` (`payments` schema — `InitialPayments`, `AddCardAndAchApiRails`, `AddNachaAndVirtualCardBatches`, `AddPositivePayControls`, `AddBai2AndThreeWayReconciliation`; `29` tables total across all 4 schemas)

Start `IpPlatform.Host.Api` on port `5080` (matching `frontend/src/environments/environment.development.ts`):

```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080
```

Verify liveness and readiness (`PostgresHealthCheck`, `MassTransitHealthCheck`, and `BlobStorageHealthCheck`):

```bash
curl -s http://localhost:5080/health/live
curl -s http://localhost:5080/health/ready
```

Expected `/health/ready` payload:

```json
{
  "status": "Healthy",
  "checks": {
    "postgres": { "status": "Healthy", "description": "PostgreSQL is reachable." },
    "rabbitmq": { "status": "Healthy", "description": "Message broker is ready." },
    "blob_storage": { "status": "Healthy", "description": "Blob storage is reachable." }
  }
}
```

#### Applying or Adding EF Core 11 Migrations Manually

If you modify an entity configuration, generate or apply migrations per Bounded Context using the local `dotnet-ef` tool:

```bash
cd backend
dotnet tool restore

# Example: apply migrations explicitly for PaymentsDbContext
dotnet tool run dotnet-ef database update \
  --project src/Modules/Payments/IpPlatform.Modules.Payments.Infrastructure \
  --startup-project src/Host.Api \
  --context PaymentsDbContext
```

Each module keeps an isolated migrations history table (`__EFMigrationsHistory`) inside its own PostgreSQL schema (`ops`, `tenancy`, `docketing`, `payments`).

---

### Step 3: Start the `Angular 22` Frontend

Open a second terminal:

```bash
cd frontend
npm install
npm start
```

Navigate to [http://localhost:4200](http://localhost:4200).

---

## 4. Using the Local Dev Role-Switcher & UI Walkthrough

In local development (`environment.devMode === true`), `DevRoleSwitcherComponent` (`frontend/src/app/core/components/dev-role-switcher.component.ts`) renders a top banner backed by `SessionContextService` (`localStorage` key `ip_platform_dev_session`). Every `/api/v1/*` call passes through `tenantContextInterceptor` (`frontend/src/app/core/interceptors/tenant-context.interceptor.ts`), which injects:

- `X-Actor-Id` (required on all `/api/*` routes)
- `X-Role` (`SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS`; backend `RequestContextMiddleware` also normalizes alias `OPS_ADMIN` → `PLATFORM_OPS`)
- `X-Tenant-Id` (tenant UUID required for all tenant-scoped operations)

### 3-Minute End-to-End UI Walkthrough

1. **Onboard a Tenant (`/onboarding` — `OnboardingPageComponent`)**:
   - Keep **Role** = `SYSTEM` in the dev banner.
   - Submit **Acme Robotics Inc.** → mints a new `TenantId` UUID, activates the \$500.00/month Standard Plan (`50,000` minor units), and issues a `SOFTWARE` invoice.
   - Copy or click the action button to load the new `TenantId` into the dev banner.
2. **Add Assets, Upload Grant PDFs & Verify Deadlines (`/portfolio` — `PortfolioPageComponent`)**:
   - Switch **Role** → `IP_MANAGER`.
   - Create an **EP Patent** (or **US Patent** / **JP Patent** / **Trademark**) and attach a `.pdf` file.
   - Click **Verify Deadline** on an `UNVERIFIED` `DocketEvent` → writes `DOCKET_EVENT_VERIFIED` to `ops.audit_entries` and enqueues `DocketEventVerifiedIntegrationEvent` in `docketing.outbox_messages`.
3. **Instruct & Finance-Approve Renewals (`/renewals` — `RenewalsPageComponent`)**:
   - Within ~250ms, `OutboxRelayWorker` relays the event through RabbitMQ to `DocketEventVerifiedConsumer`, creating an `ESTIMATED` `RenewalOrder` with an itemized quote formatted via `MoneyPipe`.
   - As `IP_MANAGER`, click **Pay** (`ESTIMATED` → `INSTRUCTED_PAY`).
   - Switch **Role** → `FINANCE_APPROVER` and click **Approve Payment** (`INSTRUCTED_PAY` → `APPROVED`).
   - For `EP` (`API_REST`) and `JP` (`LOCAL_AGENT`), `RenewalApprovedConsumer` on queue `renewals-dispatch` dispatches and reconciles automatically (`CONFIRMED_PAID`), stores the Receipt PDF in Azurite, rolls over the next `DocketEvent`, and issues a separated `RENEWAL` invoice.
   - Click **Download Receipt PDF** and inspect the **Software** vs. **Renewal** tabs under **Separated Client Invoices**.
4. **Tokenized Card & Corporate ACH Funding (`/renewals` — Slice 5)**:
   - As `COMPANY_ADMIN` or `FINANCE_APPROVER`, register a PCI-DSS SAQ-A tokenized Card (`pm_cc_*`) or Corporate ACH Bank (`ba_tok_*` with valid 9-digit ABA routing `021000021`) in **Tokenized Payment Instruments & Rail Funding**.
   - For ACH accounts registered without instant verification (`MICRO_DEPOSITS_SENT`), click **Verify 32¢ & 45¢** (3 failed attempts permanently lock the instrument).
   - Click **Auth Card** (then **Capture**) or **Pay ACH (CCD)** on any `ISSUED` invoice and watch status update (`AUTHORIZED` → `CAPTURED` or `ACCEPTED_BY_ODFI`).
5. **Simulate PTO & Rail Failures, Signed HMAC Webhooks & Ops Triage (`/ops` — `OpsPageComponent`)**:
   - Switch **Role** → `PLATFORM_OPS`.
   - Toggle Mock PTO modes (`API_REST` → `TIMEOUT`, `BULK_CSV` → `PARTIAL_FAIL`, `LOCAL_AGENT` → `FEE_VARIANCE`) or Card/ACH rail modes (`CREDIT_CARD_API` → `TIMEOUT` / `HARD_DECLINE`, `ACH_API` → `RETURN_R29`), or send a **Signed HMAC Webhook** (`payment_intent.captured`, `charge.dispute.created`, `ach.transfer.settled`, `ach.transfer.returned` `R29`, `ach.transfer.noc` `C01`).
   - Select an `OPEN` ticket from the SLA-prioritized Exception Queue and submit `CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, or `MANUAL_RECEIPT` (with a PDF upload).
6. **Treasury SFTP Batches, Positive Pay Controls & BAI2 3-Way Reconciliation (`/ops` — Slices 6–8)**:
   - **Treasury SFTP Batches (Slice 6):** Generate PGP-encrypted 94-character NACHA (`CCD`/`CTX`) and Virtual Card (`H`/`D`/`T`) batches onto `atmoz/sftp:/upload/outbound/*` with `.sha256` sidecars, then ingest bank ACKs, returns, and settlement files.
   - **Positive Pay Cutoff Queue (Slice 7):** Transmit authorized check/ACH issue files, ingest suspect items, and exercise dual-control `PAY` override (`FINANCE_APPROVER` with separation-of-duties enforcement) or fail-closed `T-15m` auto-`RETURN`.
   - **BAI2 3-Way Cash Reconciliation & Suspense Ledger (Slice 8):** Ingest ANSI X9 BAI2 bank statements (`01`/`02`/`03`/`16`/`88`/`49`/`98`/`99`) to upgrade confirmed renewals from `RECEIPT_VERIFIED_AWAITING_BAI2` → `CASH_RECONCILED` (with automatic `<= \$25.00` variance journal entries) and resolve unexplained debits/credits from the Suspense Ledger.

---

## 5. Running the Automated Test Suites (137 Tests)

### Backend (`.NET 11` — 128 Tests across 5 Projects)

> [!IMPORTANT]
> Docker must be running before executing `dotnet test`, because `IpPlatform.IntegrationTests` spins up real ephemeral containers (`postgres:16-alpine`, `rabbitmq:3-management-alpine`, `mcr.microsoft.com/azure-storage/azurite:latest`, and `atmoz/sftp:latest`) via Testcontainers.

```bash
cd backend
dotnet test IpPlatform.slnx --verbosity normal
```

| Test Project | Count | What It Verifies |
| :--- | :---: | :--- |
| `IpPlatform.Tenancy.UnitTests` | 15 | `Money` minor-unit math/currency guards, `Tenant`, `Subscription` (\$500 Standard Plan), `SoftwareInvoice` |
| `IpPlatform.Docketing.UnitTests` | 14 | `DeterministicDeadlineCalculator` (US 3.5/7.5/11.5yr, EP annual, TM 10yr, weekend rollover, next-window rollover), PDF path sanitization |
| `IpPlatform.Payments.UnitTests` | 33 | Golden Rules #1–#5 inside `RenewalOrder` & `RenewalInvoice`, `IdempotencyKey` retry increments, `SlaPriorityCalculator`, ABA mod-10 routing, raw-PAN rejection, consumer SEC code block, 3-strike micro-deposit lockout, Card Auth/Capture/Dispute, ACH `R01`/`R29`, NACHA entry-hash wrapping & batch immutability, Positive Pay dual-control & cutoff auto-`RETURN`, and 4-pass 3-way cash reconciliation (`<= \$25.00` variance vs. `> \$25.00` exception) |
| `IpPlatform.ArchitectureTests` | 44 | `NetArchTest` (`DependencyRuleTests`): pure Domain layers, zero cross-module references across all 4 Bounded Contexts, zero `float`/`double` properties, zero raw payment-card property names (`CardNumber`/`Pan`/`Cvv`/`Cvc`), zero `HttpClient` dependencies in `Payments.Application`, and `Org.BouncyCastle`/`Azure.Security.KeyVault` restricted strictly to `Infrastructure` |
| `IpPlatform.IntegrationTests` | 22 | Full HTTP + PostgreSQL + RabbitMQ + Azurite + SFTP flows (`SliceOne` through `SliceThree`, `SliceFivePaymentRailTests`, `SliceSixSftpBatchIntegrationTests`, `SliceSevenPositivePayTests`, `SliceEightBai2ReconciliationTests`): HMAC-SHA256 webhooks, 94-char NACHA/Virtual Card PGP SFTP + tamper detection, Positive Pay dual-control & cutoff defaults, ANSI BAI2 `88` continuation + control-total rejection + 3-way reconciliation + suspense resolution, audit trigger immutability, and cross-tenant `404` isolation |

Run a single test project when iterating quickly on domain logic (no Docker needed for unit/arch projects):

```bash
cd backend
dotnet test tests/IpPlatform.Payments.UnitTests
dotnet test tests/IpPlatform.ArchitectureTests
```

### Frontend (`Angular 22` + Vitest — 9 Tests across 4 Spec Files)

```bash
cd frontend
npm test -- --watch=false
npm run build
```

---

## 6. Resetting or Stopping Local Infrastructure

```bash
# Stop containers while preserving database and blob volumes
docker compose -f infra/docker-compose.yml down

# Stop containers AND wipe pg_data, azurite_data, and sftp_data volumes
docker compose -f infra/docker-compose.yml down -v
```

---

## 7. Next Guides & Architecture References

- [02 — API & Domain Cookbook (`BR-01`–`BR-09` + Slices 5–8)](02-api-and-domain-cookbook.md)
- [03 — Azure / AKS Deployment Runbook](03-azure-aks-deployment-runbook.md)
- [04 — Running Locally in Kubernetes (Minikube)](04-local-kubernetes-minikube.md)
- [As-Built Core System LLD (`Slices 0–3 & 5–8`)](../architecture/LLD-core-system.md) · [Payment Rails & Bank Reconciliation Spec (`Slices 5–8`)](../architecture/SPEC-payment-rails-and-reconciliation.md)
