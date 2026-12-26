**IP Renewal Platform** is a cloud-native, multi-tenant Intellectual Property (IP) and Trademark Management MVP modeled after enterprise LegalTech platforms. It unifies patent and trademark deadline tracking (docketing), lightweight document management, and automated global annuity/renewal payment execution into a single auditable system.

### Business Model & Core Capabilities
Companies risk permanently losing valuable patents and trademarks if government renewal deadlines are missed. This platform solves that end-to-end across two clear revenue streams: a flat **$500/month Standard Software Subscription** and transactional **Renewal Service Fees**, while strictly separating platform revenue from pass-through government Patent & Trademark Office (PTO) and local-agent fees.

Core MVP workflows (`BR-01`–`BR-09`) include multi-tenant onboarding, deterministic renewal deadline calculation with human verification, Grant and Receipt PDF attachments, itemized cost quotes, mandatory Finance approval gates, 3-way payment reconciliation, and an Operations exception queue. To reflect real-world complexity, the system simulates three distinct PTO payment channels behind a unified adapter interface: **Instant REST API** (with timeout/idempotency testing), **Bulk CSV/SFTP** (USPTO-style deposit account batches with partial-failure handling), and **Local Foreign Agent** (manual receipts and FX fee-variance handling).

### Architecture & Tech Stack
Built as a **Modular Monolith** targeting **Microsoft Azure / AKS**, the backend uses **.NET 11 (C#)**, **Clean Architecture**, and **Domain-Driven Design (DDD)** across four isolated Bounded Contexts (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) with dedicated **PostgreSQL 16** schemas, **EF Core 11**, Repository + Unit of Work, integer minor-unit `Money` Value Objects, and the **Transactional Outbox** pattern. **MassTransit** provides seamless local-to-cloud parity (**RabbitMQ** and **Azurite** in Docker Compose; **Azure Service Bus Premium** and **Azure Blob Storage** on AKS). The frontend is built with **Angular 22** (Standalone Components and Signal Forms). Automated quality gates include `NetArchTest` architecture fitness tests, Testcontainers integration suites, and a structured **Google Antigravity** 5-stage agentic delivery workflow (`Planner → Builder → Reviewer → QA → Deployer`).

---

### Documentation & Interactive Architecture Portal

Explore the platform visually or jump straight into copy-paste recipes and runbooks:

- **[Interactive Animated Architecture Portal (`docs/interactive/index.html`)](docs/interactive/index.html)** — Self-contained, offline HTML/SVG/JS portal featuring:
  - Animated 9-step End-to-End Request Flow (`Play` / `Pause` / `Step` controls with live C# file & SQL table inspector)
  - Interactive Payment State Machine Simulator (`Happy Path`, `API Timeout`, `Bulk Partial Fail`, `Agent Fee Variance`, `Let Lapse`)
  - Concentric Clean Architecture Ring & 4 Bounded Context Explorer (`NetArchTest` rules + schema map)
  - Live **Local Docker Compose ↔ Azure / AKS** Architecture Parity Switch & instant global search filter
- **Deep-Dive Engineering Guides (`docs/guides/`)**:
  1. **[01 — Developer Quickstart Guide](docs/guides/01-developer-quickstart.md)** — Local Docker Compose setup, EF Core 11 migrations, Angular 22 dev role-switcher walkthrough, and running the 92-test suite.
  2. **[02 — API & Domain Cookbook (`BR-01`–`BR-09`)](docs/guides/02-api-and-domain-cookbook.md)** — Copy-paste `curl` examples, sample JSON payloads, fee schedule table, and triggering all 3 Mock PTO `simulate_mode` failure modes.
  3. **[03 — Azure / AKS Deployment Runbook](docs/guides/03-azure-aks-deployment-runbook.md)** — Private Link VNet topology, Terraform resource reference, Helm + Key Vault CSI + Workload Identity, KEDA autoscaling on `renewals-dispatch`, and GitHub Actions OIDC CI/CD.
- **Specification & Slice Plans**:
  - [Domain Primer & Plain-English BRD](docs/ip_platform_domain_primer_and_brd.md) · [MVP Solution Architecture Document (SAD)](docs/ip_platform_mvp_sad.md) · [Vertical-Slice Delivery Plans (`docs/plans/`)](docs/plans/)

---

### Running Locally

#### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/) (`11.0.x`)
- [Node.js](https://nodejs.org/) (v22+ / npm 11+)
- [Docker](https://www.docker.com/) & Docker Compose

#### 1. Start Local Infrastructure
From the repository root, start PostgreSQL 16, RabbitMQ, Azurite (Azure Storage emulator), and the mock SFTP server:

```bash
docker compose -f infra/docker-compose.yml up -d
```

| Service | Container | Default Endpoint | Local Credentials |
| :--- | :--- | :--- | :--- |
| PostgreSQL 16 | `ip-platform-postgres` | `localhost:5432` (db: `ip_platform`) | `ip_user` / `ip_local_dev_password` |
| RabbitMQ | `ip-platform-rabbitmq` | AMQP `localhost:5672` / UI [http://localhost:15672](http://localhost:15672) | `guest` / `guest` |
| Azurite | `ip-platform-azurite` | Blob `10000`, Queue `10001`, Table `10002` | Standard Azurite dev key |
| Mock SFTP | `ip-platform-sftp` | `localhost:2222` (`/upload`) | `pto_bulk` / `pto_local_pass` |

#### 2. Run the Backend API (.NET 11)
Start `Host.Api` in `Development` mode on port `5080` (matching `frontend/src/environments/environment.development.ts`). In `Development`, EF Core 11 migrations (`ops`, `tenancy`, `docketing`, `payments`) apply automatically on startup and the Transactional Outbox Relay Worker connects to RabbitMQ:

```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080
```

Verify readiness (checks PostgreSQL, RabbitMQ, and Azurite Blob Storage connectivity):

```bash
curl -s http://localhost:5080/health/ready
```

> **Storage & SFTP configuration (`AzureBlob`, `Sftp`):** Locally, `appsettings.json` connects to Azurite using `UseDevelopmentStorage=true` (auto-creating private container `ip-documents`) and `atmoz/sftp` on `localhost:2222` (`pto_bulk` / `pto_local_pass`, `/upload`) for USPTO-style Bulk CSV batches. On Azure/AKS, set `AzureBlob__AccountName` (or `AzureBlob__ServiceUri`) and `AzureBlob__ContainerName` to authenticate via AKS Workload Identity (`DefaultAzureCredential`) with zero static keys; KEDA scales on the `renewals-dispatch` queue.
>
> **Auth headers:** `/api/v1/*` endpoints require `X-Actor-Id` and `X-Role` (`SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS` / alias `OPS_ADMIN`) plus `X-Tenant-Id` for tenant-scoped operations.

#### 3. Run the Frontend (Angular 22)
In a separate terminal:

```bash
cd frontend
npm install
npm start
```

Open [http://localhost:4200](http://localhost:4200) in your browser. Use the local dev role-switcher banner and primary navigation bar to switch between:
- **`/onboarding`** (`BR-01`, `BR-08`) — Tenant onboarding (`SYSTEM`) and software subscription invoices.
- **`/portfolio`** (`BR-02`, `BR-09`) — IP asset creation with Grant PDF upload (`IP_MANAGER`), deterministic renewal deadlines, deadline verification (`IP_MANAGER`), and tenant-scoped PDF downloads.
- **`/renewals`** (`BR-03`, `BR-04`, `BR-06`, `BR-08`) — Itemized renewal quotes, Pay/Lapse decisions (`IP_MANAGER`), Finance approval gate (`FINANCE_APPROVER`), Receipt PDF downloads, and separated Software vs. Renewal invoices.
- **`/ops`** (`BR-05`, `BR-07`) — Mock PTO failure-mode simulator (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`), Bulk CSV SFTP batch flush, and SLA-prioritized Ops Exception Queue (`PLATFORM_OPS`).

#### 4. Run Tests
- **Backend** (unit tests for `Tenancy`, `Docketing`, & `Payments`, `NetArchTest` architecture fitness tests across all 4 modules, and Testcontainers PostgreSQL 16 + RabbitMQ 3 + Azurite + `atmoz/sftp` integration tests — requires Docker running):
  ```bash
  cd backend
  dotnet test IpPlatform.slnx
  ```
- **Frontend** (Vitest unit tests):
  ```bash
  cd frontend
  npm test -- --watch=false
  ```

#### 5. Implemented API Endpoints (Full MVP: `BR-01`–`BR-09`)
| Method & Endpoint | Role(s) | BRD |
| :--- | :--- | :--- |
| `POST /api/v1/tenants` | `SYSTEM` | `BR-01` |
| `POST /api/v1/assets` | `IP_MANAGER` | `BR-02` |
| `GET /api/v1/assets` | Tenant roles | `BR-02` |
| `POST /api/v1/docket-events/{id}/verify` | `IP_MANAGER` | `BR-02` |
| `GET /api/v1/renewals` | Tenant roles | `BR-03` |
| `POST /api/v1/renewals/{id}/instruct` | `IP_MANAGER` | `BR-03` |
| `POST /api/v1/renewals/{id}/approve` | `FINANCE_APPROVER` | `BR-04` |
| `POST /api/v1/renewals/bulk/dispatch` | `PLATFORM_OPS`, `FINANCE_APPROVER`, `SYSTEM` | `BR-05` |
| `GET /api/v1/ops/exceptions` | `PLATFORM_OPS`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER` | `BR-07` |
| `POST /api/v1/ops/exceptions/{id}/resolve` | `PLATFORM_OPS` (`OPS_ADMIN`) | `BR-07` |
| `GET /api/v1/invoices` (`?type=SOFTWARE\|RENEWAL`) | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `BR-08` |
| `POST /api/v1/documents` (multipart PDF) | `IP_MANAGER`, `PLATFORM_OPS` | `BR-09` |
| `GET /api/v1/documents/{id}/download` | Tenant roles (strict `tenant_id` check; `404` cross-tenant) | `BR-09` |
| `GET` / `POST /api/v1/mocks/pto/{channel}/mode` | `PLATFORM_OPS`, `SYSTEM` | `BR-05` |

#### 6. Stop Local Infrastructure
```bash
docker compose -f infra/docker-compose.yml down
```
Pass `-v` (`docker compose -f infra/docker-compose.yml down -v`) to also wipe local PostgreSQL, Azurite, and SFTP volumes.



