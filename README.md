# IP & Trademark Renewal Platform — Enterprise .NET 11 + Angular 22 + Azure/AKS Reference Architecture

![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet)
![Angular 22](https://img.shields.io/badge/Angular-22_Signal_Forms-DD0031?style=flat-square&logo=angular)
![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16_(4_Schemas)-336791?style=flat-square&logo=postgresql)
![MassTransit](https://img.shields.io/badge/Messaging-MassTransit_(RabbitMQ_%7C_Azure_Service_Bus)-00A4EF?style=flat-square)
![Azure AKS](https://img.shields.io/badge/Cloud-Azure_AKS_%2B_Terraform_%2B_Helm_%2B_KEDA-0078D4?style=flat-square&logo=microsoftazure)
![Tests](https://img.shields.io/badge/Tests-138_Passing_(Unit_%2B_NetArchTest_%2B_Testcontainers_%2B_Vitest)-10B981?style=flat-square)
[![Complete Project Handbook](https://img.shields.io/badge/Project_Handbook-GitHub_Pages_%E2%86%92-38BDF8?style=flat-square)](https://krishj9.github.io/IP-Renewal-Platform-Azure/interactive/)

> A **reference architecture and learning prototype** demonstrating a multi-tenant **Modular Monolith** modeled on the IP & trademark renewal domain—where missed deadlines lose rights and double-retrying a timeout causes duplicate charges. Built end-to-end with **.NET 11**, **Clean Architecture**, **Domain-Driven Design (DDD)**, **Angular 22 Signal Forms**, **Transactional Outbox**, and **Local Docker Compose ↔ Azure/AKS** parity.
>
> *Disclaimer: This repository is a non-commercial educational/reference implementation using simulated Patent & Trademark Offices (Mock PTOs) and mock payment tokens. It is **not** a commercial product or a SaaS offering.*

[![End-to-End Renewal Execution Pipeline — Click to Open Complete Project Handbook](docs/assets/architecture-flow.svg)](https://krishj9.github.io/IP-Renewal-Platform-Azure/interactive/)

---

## Highlights

- **Realistic Domain Modeling & Financial Safety Patterns** — Models two separated billing streams (a simulated `$500/month` subscription vs. transactional service fees + pass-through government/agent fees), dual-role payment approvals, 3-way receipt reconciliation, and a database-enforced immutable audit log.
- **Modern .NET 11 & Angular 22 Implementation** — Pure zero-dependency Domain layer, integer minor-unit `Money` Value Objects (zero `float`/`double` allowed anywhere), MediatR CQRS-lite, EF Core 11 fail-closed tenant query filters, and Angular 22 Standalone Components with `@angular/forms/signals`.
- **Simulated Failure Modes Across 3 Mock PTO Channels** — Toggle deterministic failure modes live in the UI (`TIMEOUT`, `HTTP_500`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE`) across **Instant REST**, **Bulk CSV over SFTP**, and **Foreign Local Agent** adapters—then triage exceptions in an SLA-ranked Operations Queue.
- **Local Docker Compose to Azure/AKS Parity** — Runs entirely locally via Docker Compose (`PostgreSQL 16`, `RabbitMQ`, `Azurite`, `atmoz/sftp`, `mock-bank-gateway`) with companion Terraform, Helm, Workload Identity (zero static secrets), Private Link, and KEDA queue-depth autoscaling manifests for Azure/AKS.
- **One-Stop Project Architecture Handbook** — [GitHub Pages handbook](https://krishj9.github.io/IP-Renewal-Platform-Azure/interactive/) (or open `docs/interactive/index.html` locally offline / Print to PDF) covering the entire project in one shareable file: design philosophy, overall architecture, all 4 bounded contexts, 19 aggregates, domain & integration events, 29 tables, 41 endpoints, and Local ↔ Minikube ↔ Azure/AKS parity.
- **Structured Agentic Delivery Workflow (`.agents/`)** — Includes a 5-stage engineering loop (`01-planner` → `02-builder` → `03-reviewer` → `04-qa` → `05-deployer`) and 44 `NetArchTest` fitness tests that prevent architectural drift, PCI raw-PAN exposure, and crypto package leaks automatically.

---

## System Architecture At a Glance

```mermaid
flowchart LR
    subgraph UI["Angular 22 SPA (:4200)"]
        DEV["DEV MODE Role Switcher"]
        SPA["Onboarding | Portfolio | Renewals | Ops"]
    end

    subgraph Monolith[".NET 11 Modular Monolith (:5080)"]
        API["ASP.NET Core 11 Minimal APIs"]
        BC1["Tenancy (tenancy)"]
        BC2["Docketing (docketing)"]
        BC3["Payments (payments)"]
        BC4["OpsAudit (ops)"]
        RELAY["OutboxRelayWorker"]
    end

    subgraph Infra["Local Docker Compose  <-->  Azure / AKS"]
        PG[("PostgreSQL 16 (4 Isolated Schemas)")]
        BUS[("RabbitMQ  <-->  Azure Service Bus")]
        BLOB[("Azurite  <-->  Azure Blob Storage")]
        SFTP[("atmoz/sftp (Bulk CSV Batches)")]
    end

    DEV --> SPA
    SPA -->|"X-Tenant-Id, X-Actor-Id, X-Role"| API
    API --> BC1 & BC2 & BC3 & BC4
    BC1 & BC2 & BC3 & BC4 --> PG
    BC2 & BC3 --> BLOB
    BC3 --> SFTP
    RELAY --> PG
    RELAY <--> BUS
    BUS <-->|"queue: renewals-dispatch"| BC3
    BUS <--> BC2
```

---

## Up & Running Locally in 60 Seconds

> **Full Setup Guide:** See **[00 — Local Setup Guide (Docker Compose & Minikube)](docs/guides/00-local-setup-guide.md)** for complete step-by-step instructions, port overrides, environment variables, and troubleshooting across both Docker Compose and local Kubernetes (Minikube).

### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/) (`11.0.x`)
- [Node.js](https://nodejs.org/) (`v22+` / `npm 11+`)
- [Docker](https://www.docker.com/) & Docker Compose

### 1. Boot Local Infrastructure (PostgreSQL, RabbitMQ, Azurite, SFTP, Mock Bank Gateway)
```bash
docker compose -f infra/docker-compose.yml up -d
```

| Service | Container | Local Endpoint | Default Dev Credentials |
| :--- | :--- | :--- | :--- |
| **PostgreSQL 16** | `ip-platform-postgres` | `localhost:5432` (db: `ip_platform`) | `ip_user` / `ip_local_dev_password` |
| **RabbitMQ 3** | `ip-platform-rabbitmq` | AMQP `localhost:5672` · UI [http://localhost:15672](http://localhost:15672) | `guest` / `guest` |
| **Azurite Blob** | `ip-platform-azurite` | Blob `10000` (container: `ip-documents`) | `UseDevelopmentStorage=true` |
| **Mock SFTP** | `ip-platform-sftp` | `localhost:2222` (`/upload`) | `pto_bulk` / `pto_local_pass` |
| **Mock Bank Gateway** | `ip-platform-mock-bank` | `http://localhost:8090` (Scalar `/scalar/v1`) | `X-Mock-Behavior` / `/mock-gw/admin/*` ([Architecture Guide](https://krishj9.github.io/IP-Renewal-Platform-Azure/architecture/mock-bank-gateway.html)) |

### 2. Start the `.NET 11` Modular Monolith API
In `Development` mode, EF Core 11 migrations (`ops`, `tenancy`, `docketing`, `payments`) run automatically on startup and `OutboxRelayWorker` connects to RabbitMQ:

```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080
```

Verify all three backing services (`postgres`, `rabbitmq`, `blob_storage`) report `Healthy`:
```bash
curl -s http://localhost:5080/health/ready
```

### 3. Start the `Angular 22` Frontend
In a second terminal:
```bash
cd frontend
npm install
npm start
```

Open **[http://localhost:4200](http://localhost:4200)**.

> **Clean Teardown:** Run `docker compose -f infra/docker-compose.yml down` to stop containers (add `-v` to wipe local PostgreSQL, Azurite, and SFTP volumes).

### Running in Local Kubernetes (Minikube)
Prefer testing in a local cluster? Build the images inside Minikube and deploy the self-contained manifest [`infra/k8s/local-minikube.yaml`](infra/k8s/local-minikube.yaml) (all 4 backing services + API + Nginx SPA, no Azure account required):

```bash
minikube start --driver=docker --cpus=4 --memory=6144
eval $(minikube -p minikube docker-env)
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend
kubectl apply -f infra/k8s/local-minikube.yaml
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

See the full walkthrough (readiness checks, RabbitMQ UI, SFTP inspection, smoke test, and teardown) in **[04 — Running Locally in Kubernetes (Minikube)](docs/guides/04-local-kubernetes-minikube.md)**.

---

## Take the 2-Minute Interactive Tour (Break a PTO Payment on Purpose!)

The top **`DEV MODE` Role Switcher** banner in the Angular 22 app lets you hot-swap personas (`X-Role`, `X-Actor-Id`, `X-Tenant-Id`) without logging in and out:

1. **Onboard a Company (`/onboarding` as `SYSTEM`)**
   Sign up **Acme Robotics Inc.** onto the `$500.00/month` Standard Plan → mints an isolated `TenantId` UUID and issues an initial `SOFTWARE` invoice. Load the new `TenantId` into the top banner.
2. **Calculate & Verify Deadlines (`/portfolio` as `IP_MANAGER`)**
   Add a **U.S. Patent** (`US`), **European Patent** (`EP`), or **Japanese Patent** (`JP`) and attach a **Grant PDF** (SHA-256 hashed into Azurite). Click **Verify Deadline** → triggers an atomic Outbox event that auto-quotes a `RenewalOrder`.
3. **Approve & Reconcile a Renewal (`/renewals` as `IP_MANAGER` → `FINANCE_APPROVER`)**
   Click **Pay** as `IP_MANAGER`, then switch to `FINANCE_APPROVER` and click **Approve Payment** (try approving *before* `IP_MANAGER` clicks Pay to watch Golden Rule #1 block it with `409 Conflict`!). Once reconciled (`CONFIRMED_PAID`), download the official **Receipt PDF**, verify the next deadline rolled over automatically, and compare the **Software** vs. **Renewal** invoice tabs.
4. **Simulate Real-World Chaos (`/ops` as `PLATFORM_OPS`)**
   Flip `API_REST` to **`TIMEOUT`**, `BULK_CSV` to **`PARTIAL_FAIL`**, or `LOCAL_AGENT` to **`FEE_VARIANCE`**. Approve a new renewal to watch the platform prevent duplicate charges, route the failure into the SLA-prioritized **Exception Queue**, and let you resolve it via **Controlled Retry** (minting a fresh `{orderId}:2` `IdempotencyKey`) or **Manual Receipt PDF** upload.

---

## The 5 Golden Business Rules (Enforced in Domain Code & SQL)

| # | Golden Business Rule | Where & How It Is Enforced |
| :-: | :--- | :--- |
| **1** | **No Silent Payments** | `RenewalOrder.Approve()` + `ApproveRenewalCommandHandler` reject any dispatch unless *both* `IP_MANAGER` instructed `PAY` and `FINANCE_APPROVER` approved. |
| **2** | **"Sent" Is Not "Paid"** | Outbound submission transitions to `DISPATCHED` → `AWAITING_CONFIRMATION`. Only `ReconcileReceiptCommandHandler` with a stored Receipt PDF can set `CONFIRMED_PAID`. |
| **3** | **Never Auto-Retry Timeouts** | On `TimeoutException`, `DispatchRenewalCommandHandler` holds the order in `AWAITING_CONFIRMATION`, runs a read-only `CheckPtoStatus` check, and alerts Ops—zero double-pay. |
| **4** | **Unchangeable History** | `AuditSaveChangesInterceptor` writes `before_json` / `after_json` snapshots in the caller's DB transaction; PostgreSQL trigger `trg_audit_entries_immutable` blocks `UPDATE` and `DELETE`. |
| **5** | **Honest Accounting** | `Money` uses `long AmountMinorUnits` only (`NetArchTest` fails the build on any `float`/`double`), and `RenewalInvoice` separates `PASS_THROUGH_PTO_FEE` & `PASS_THROUGH_AGENT_FEE` from `PLATFORM_SERVICE_FEE`. |

---

## Modular Monolith Structure & Bounded Contexts

Four strictly isolated Bounded Contexts share zero cross-module code references (verified by 44 `NetArchTest` rules) and communicate exclusively through shared `BuildingBlocks` contracts and MassTransit integration events:

| Bounded Context | PostgreSQL Schema | Core Aggregates & Services | Angular 22 Route |
| :--- | :--- | :--- | :--- |
| **`Tenancy`** (`BR-01`, `BR-08`) | `tenancy` | `Tenant`, `Subscription`, `SoftwareInvoice` | `/onboarding` |
| **`Docketing`** (`BR-02`, `BR-09`) | `docketing` | `IpAsset`, `DocketEvent`, `DocumentAttachment`, `DeterministicDeadlineCalculator` | `/portfolio` |
| **`Payments`** (`BR-03`–`BR-06`, `BR-08`) | `payments` | `RenewalOrder`, `PtoTransaction`, `RenewalInvoice`, 3 Mock PTO Adapters (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`) | `/renewals` |
| **`OpsAudit`** (`BR-07`, Audit) | `ops` | `AuditEntry` (immutable trigger), `ExceptionTicket`, `SlaPriorityCalculator` | `/ops` |

```text
.
├── backend/
│   ├── IpPlatform.slnx                 # 21 .NET 11 projects (TreatWarningsAsErrors=true)
│   ├── src/
│   │   ├── BuildingBlocks/             # Pure Domain Money VO, Outbox, UoW, Audit Interceptor
│   │   ├── Modules/                    # Tenancy | Docketing | Payments | OpsAudit (Domain/App/Infra)
│   │   └── Host.Api/                   # Minimal APIs, Middleware, MassTransit, OutboxRelayWorker
│   └── tests/                          # UnitTests (62) + ArchitectureTests (44) + Testcontainers (22)
├── frontend/                           # Angular 22 Standalone Components, Signal Forms, Vitest (10)
├── services/
│   └── mock-bank-gateway/              # Standalone .NET 11 Mock Payment Gateway & Bank Simulator (:8090)
├── infra/                              # Docker Compose, Minikube/Desktop K8s, Terraform, Helm (incl. sandbox)
│   ├── docker-compose.yml              # PostgreSQL 16 + RabbitMQ + Azurite + atmoz/sftp + Mock Bank Gateway
│   ├── terraform/                      # Private-Link Azure AKS, PG Flexible, ASB Premium, Blob, KV
│   ├── helm/ip-platform/               # Non-root pods, Key Vault CSI, Workload Identity, KEDA
│   └── scripts/deploy-azure.sh         # One-command Terraform + ACR buildx + Helm rollout
├── docs/
│   ├── architecture/                   # As-Built Core LLD (.md + .html SVGs) & Payment Rails Spec
│   ├── interactive/index.html          # One-Stop Complete Project Architecture Handbook (offline & print-ready)
│   ├── guides/                         # Quickstart, curl Cookbook, Azure/AKS & Minikube Runbooks
│   ├── samples/                        # Ready-to-use mock PDFs, CSV, NACHA, BAI2 & Positive Pay files
│   └── plans/                          # Vertical-slice plans (Slices 0–9) & ML extension plans (ml-00–03)
└── .agents/                            # Rules & 5-gate agentic skills (Planner -> Deployer)
```

---

## Project Handbook & Deep-Dive Documentation

GitHub's code viewer displays raw HTML source for `.html` files in a repo, so view them via **GitHub Pages** (auto-published by [`.github/workflows/pages.yml`](.github/workflows/pages.yml) once **Settings → Pages → Source: GitHub Actions** is enabled) or open them locally after cloning (`open docs/interactive/index.html`):

- **[Complete Project Architecture Handbook (One-Stop Shareable Guide)](https://krishj9.github.io/IP-Renewal-Platform-Azure/interactive/)**
  - **Overall Architecture & Design Philosophy** (Modular Monolith, Clean Architecture rings, 5 Golden Rules, 44 `NetArchTest` guardrails, 5-gate delivery loop)
  - **All 4 Bounded Contexts in Full** (`Tenancy`, `Docketing`, `Payments & Treasury`, `OpsAudit`) with all 19 aggregates, 6 child entities, value objects, and domain services
  - **Event-Driven Choreography & State Machines** (9 Domain Events, 8 Integration Events, 6 MassTransit Consumers, 7 PTO/Treasury failure scenarios)
  - **Full Codebase Catalogs & Cloud Parity** (29 PostgreSQL tables, 41 REST endpoints, Angular 22 UI, side-by-side Local Docker ↔ Minikube ↔ Azure/AKS matrix, Print/PDF ready)
- **[Visual Core System LLD (HTML + 7 SVG Diagrams)](https://krishj9.github.io/IP-Renewal-Platform-Azure/architecture/LLD-core-system.html)** *(or open [`docs/architecture/LLD-core-system.html`](docs/architecture/LLD-core-system.html) locally offline)*
- **[Mock Bank Gateway — Capabilities & Inter-Service Communication (HTML + 3 SVG Diagrams)](https://krishj9.github.io/IP-Renewal-Platform-Azure/architecture/mock-bank-gateway.html)** *(or open [`docs/architecture/mock-bank-gateway.html`](docs/architecture/mock-bank-gateway.html) locally offline)* — Standalone `.NET 11` acquirer & treasury bank simulator covering Card/ACH REST, HMAC-SHA256 webhooks, PGP SFTP exchange, Positive Pay, BAI2, and 6 chaos modes.
- **[Developer Onboarding Slide Deck](https://krishj9.github.io/IP-Renewal-Platform-Azure/ip-platform-onboarding-presentation.html)** *(rendered HTML presentation)*
- **Engineering Guides (`docs/guides/`)**
  0. **[00 — Local Setup Guide (Docker Compose & Minikube)](docs/guides/00-local-setup-guide.md)** — Complete side-by-side setup instructions, prerequisites, smoke tests, env vars, and troubleshooting for both Docker Compose and Minikube.
  1. **[01 — Developer Quickstart Guide](docs/guides/01-developer-quickstart.md)** — Local Docker setup, EF Core 11 migrations, dev role-switcher tour, and test commands.
  2. **[02 — API & Domain Cookbook (`BR-01`–`BR-09`)](docs/guides/02-api-and-domain-cookbook.md)** — Copy-paste `curl` recipes, sample JSON responses, fee table, and Mock PTO chaos modes.
  3. **[03 — Azure / AKS Deployment Runbook](docs/guides/03-azure-aks-deployment-runbook.md)** — Private Link VNet topology, Terraform, Helm, Workload Identity, Key Vault CSI, KEDA scaling, and GitHub Actions OIDC ([`.github/workflows/ci-cd.yml`](.github/workflows/ci-cd.yml)).
  4. **[04 — Local Kubernetes (Minikube) Guide](docs/guides/04-local-kubernetes-minikube.md)** — Deploy the full stack into Minikube using [`infra/k8s/local-minikube.yaml`](infra/k8s/local-minikube.yaml).
- **Specs, Samples & Delivery Plans**
  - [As-Built Core System LLD (`Slices 0–3 & 5–8`)](docs/architecture/LLD-core-system.md) · [Payment Rails & Bank Reconciliation Spec (design doc for now-implemented `Slices 5–8`)](docs/architecture/SPEC-payment-rails-and-reconciliation.md) · [Sample Mock Files (`docs/samples/`)](docs/samples/README.md) · [Domain Primer & Plain-English BRD](docs/ip_platform_domain_primer_and_brd.md) · [MVP Solution Architecture Document (SAD)](docs/ip_platform_mvp_sad.md) · [Vertical-Slice & ML Plans (`docs/plans/`)](docs/plans/)

---

## Run the 138-Test Verification Suite

Requires Docker running for the real 4-container Testcontainers integration suite (`PostgreSQL 16` + `RabbitMQ 3` + `Azurite` + `atmoz/sftp`):

```bash
# Backend: 62 Domain Unit + 44 NetArchTest Fitness + 22 Testcontainers Integration = 128 tests
cd backend
dotnet test IpPlatform.slnx

# Frontend: 10 Angular 22 Vitest component tests + production bundle verification
cd ../frontend
npm test -- --watch=false && npm run build
```

---

## Upcoming Use Cases *(Not Yet Implemented)*

> [!NOTE]
> The items below are **upcoming** capabilities and are **not** built in the current reference prototype. Today, the codebase uses flat USD mock fee constants, simulated PTO/bank adapters, and manual HTTP triggers for batch exports.

| Status | Area | Upcoming Capability | Today's Prototype Behavior |
| :---: | :--- | :--- | :--- |
| **`UPCOMING`** | **Annuity Fee Schedules** | Year-indexed, jurisdiction-specific progressive official fee tables (e.g., escalating EPO annual fees, national schedules). | Hardcoded flat USD quotes in `FeeScheduleCalculator.cs` (`US`: `$2,000` / `$3,760` / `$7,700`; `API_REST`: `$1,200`; `LOCAL_AGENT`: `$950` + `$150`). |
| **`UPCOMING`** | **Multi-Currency & FX** | Multi-currency quoting, invoicing, and live FX rate conversion with settlement spread tracking. | All amounts are `USD` only; FX impact is simulated solely as a `+$120.00` `FEE_VARIANCE` exception in `MockAgentPtoAdapter`. |
| **`UPCOMING`** | **Entity Tiers & Surcharges** | Patent entity-size pricing (e.g., USPTO Large / Small / Micro), excess claim/page fees, and calculated grace-period late surcharges. | Grace-period *end dates* are computed, but late *fees*, entity tiers, and claim/page surcharges are not calculated. |
| **`UPCOMING`** | **Jurisdiction & Holiday Rules** | Public holiday calendars per patent office and post-grant national validations (e.g., EP validation countries). | Covers `US` (`3.5` / `7.5` / `11.5 yr`), `EP` (annual `YR-03`–`YR-20`), and generic annual fallback with weekend rollover only. |
| **`UPCOMING`** | **Scheduled Batch Exports** | Automated cron/timer scheduling (Kubernetes `CronJob` or `BackgroundService` in `Host.Api`) for CSV, NACHA, Virtual Card, and Positive Pay exports. | No automatic scheduler exists; all batch exports are triggered manually via HTTP endpoints or the Ops UI. |
| **`UPCOMING`** | **Pay-Window Filtering** | Due-date cutoffs (e.g., dispatch `APPROVED` orders due within *N* days) to avoid paying renewals months early. | `POST /api/v1/renewals/bulk/dispatch` includes every `APPROVED` `BULK_CSV` order for the tenant regardless of `DueDate`. |
| **`UPCOMING`** | **Omnibus Batching** | Optional multi-tenant consolidation into a single USPTO deposit-account or bank submission with per-tenant ledger allocation. | Each batch dispatch call is strictly scoped to a single `X-Tenant-Id`. |
| **`UPCOMING`** | **Live PTO & Bank Connectors** | Real integrations with patent offices, foreign agents, and treasury banks. | Simulated via mock PTO adapters and the standalone `mock-bank-gateway` service. |
| **`UPCOMING`** | **Phase 2 BRD & ML Extensions** | `BR-10` Ideation & Prior-Art, `BR-11` Outside Counsel & LEDES, `BR-12` Analytics & Valuation, plus optional ML plans ([`docs/plans/ml-00`–`ml-03`](docs/plans/)). | Documented in the BRD and planning docs only; no production code. |

---

## REST API Quick Reference (`BR-01` – `BR-09`)

> `/api/v1/*` endpoints expect `X-Actor-Id` and `X-Role` (`SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS` / alias `OPS_ADMIN`), plus `X-Tenant-Id` on tenant-scoped routes. Storage (`AzureBlob`) and SFTP (`Sftp`) default to local Azurite (`UseDevelopmentStorage=true`, container `ip-documents`) and `localhost:2222` (`/upload`), switching to AKS Workload Identity (`DefaultAzureCredential`) via `AzureBlob__AccountName` and KEDA scaling on queue `renewals-dispatch`.

| Method & Endpoint | Allowed Role(s) | BRD | Description |
| :--- | :--- | :---: | :--- |
| `GET /health/live` · `GET /health/ready` | Public probes | Infra | Liveness + PostgreSQL, RabbitMQ, and Blob Storage readiness |
| `POST /api/v1/tenants` | `SYSTEM` | `BR-01` | Onboard tenant, activate `$500/mo` Standard Plan, issue `SOFTWARE` invoice |
| `POST /api/v1/assets` · `GET /api/v1/assets` | `IP_MANAGER` / Tenant roles | `BR-02` | Create patent/trademark with deterministic `UNVERIFIED` deadlines; list portfolio |
| `POST /api/v1/docket-events/{id}/verify` | `IP_MANAGER` | `BR-02` | Verify deadline, write immutable audit entry, enqueue Outbox quote event |
| `GET /api/v1/renewals` | Tenant roles | `BR-03` | List renewal orders, itemized fee breakdowns, attempts, and receipt IDs |
| `POST /api/v1/renewals/{id}/instruct` | `IP_MANAGER` | `BR-03` | Record `PAY` or `LAPSE` decision on an `ESTIMATED` renewal |
| `POST /api/v1/renewals/{id}/approve` | `FINANCE_APPROVER` | `BR-04` | Finance approval gate; enqueues dispatch onto `renewals-dispatch` |
| `POST /api/v1/renewals/bulk/dispatch` | `PLATFORM_OPS`, `FINANCE_APPROVER`, `SYSTEM` | `BR-05` | **Manually** bundle all `APPROVED` `BULK_CSV` orders for one tenant (no date cutoff or scheduler) into a CSV uploaded to SFTP `/upload` |
| `GET` / `POST /api/v1/mocks/pto/{channel}/mode` | `PLATFORM_OPS`, `SYSTEM` | `BR-05` | Inspect or toggle `SUCCESS`, `TIMEOUT`, `HTTP_500`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE` |
| `GET /api/v1/ops/exceptions` | Tenant roles | `BR-07` | List SLA-prioritized (`CRITICAL`..`LOW`) payment exceptions |
| `POST /api/v1/ops/exceptions/{id}/resolve` | `PLATFORM_OPS` (`OPS_ADMIN`) | `BR-07` | Resolve via `CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, or `MANUAL_RECEIPT` |
| `GET /api/v1/invoices` (`?type=SOFTWARE\|RENEWAL`) | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `BR-08` | List separated software vs. renewal invoices (pass-through vs. service revenue) |
| `POST /api/v1/documents` | `IP_MANAGER`, `PLATFORM_OPS` | `BR-09` | Multipart `%PDF-` upload (`<= 20 MB`) to Blob Storage with SHA-256 digest |
| `GET /api/v1/documents/{id}/download` | Tenant roles (`404` cross-tenant) | `BR-09` | Tenant-isolated Grant & Receipt PDF streaming (`nosniff` + `X-Document-Sha256`) |
| `POST` / `GET /api/v1/payment-instruments` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `Slice 5` | Register/list PCI-DSS SAQ-A Card (`pm_cc_*`) & ACH (`ba_tok_*`) vault instruments |
| `POST /api/v1/payment-instruments/{id}/verify-microdeposits` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `Slice 5` | Verify 2-amount ACH micro-deposits (3-strike permanent lockout) |
| `POST` / `GET /api/v1/payments/instructions` · `/{id}/capture` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `Slice 5` | Execute Card Auth/Capture & B2B `CCD`/`CTX` ACH funding instructions |
| `POST /api/v1/webhooks/payments/{provider}` | HMAC-SHA256 Signed (`±300s`) | `Slice 5` | Idempotent Card capture/chargeback & ACH settle/return (`R01`–`R29`)/NOC webhook ingress |
| `GET` / `POST /api/v1/mocks/rails/{rail}/mode` · `/simulate-webhook` | `PLATFORM_OPS`, `SYSTEM` | `Slice 5` | Toggle Card/ACH rail chaos modes & simulate signed provider webhooks |
| `POST /api/v1/payments/batches/{nacha\|virtual-card}/dispatch` · `GET /api/v1/payments/batches` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `Slice 6` | Generate & upload PGP-encrypted 94-byte NACHA (`CCD`/`CTX`) & Virtual Card SFTP batches |
| `POST /api/v1/mocks/bank-sftp/simulate-inbound` | `PLATFORM_OPS`, `SYSTEM` | `Slice 6` | Drop PGP-signed bank `ACK`/`NAK`, NACHA `799` return (`R02`), or Virtual Card settlement files |
| `POST /api/v1/payments/positive-pay/issues/transmit` · `GET /api/v1/ops/positive-pay/exceptions` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `Slice 7` | Transmit PGP Check/ACH Positive Pay issue files & view cutoff exception queue |
| `POST /api/v1/ops/positive-pay/exceptions/{id}/decide` · `/enforce-cutoff` | `FINANCE_APPROVER` (`PAY`), `PLATFORM_OPS` (`RETURN`) | `Slice 7` | Dual-control `PAY`/`RETURN` decisions & fail-closed T-15m auto-`RETURN` enforcement |
| `POST /api/v1/ops/reconciliation/bai2/ingest` · `GET /api/v1/ops/reconciliation/summary` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `Slice 8` | Fail-closed ANSI X9 BAI2 parser & deterministic 4-pass 3-way cash reconciliation |
| `GET /api/v1/ops/reconciliation/suspense` · `POST .../suspense/{id}/resolve` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `Slice 8` | Inspect & resolve unmatched bank cash / over-tolerance Suspense Ledger entries |
