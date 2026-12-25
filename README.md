**IP Renewal Platform** is a cloud-native, multi-tenant Intellectual Property (IP) and Trademark Management MVP modeled after enterprise LegalTech platforms such as Anaqua’s AQX. It unifies patent and trademark deadline tracking (docketing), lightweight document management, and automated global annuity/renewal payment execution into a single auditable system.

### Business Model & Core Capabilities
Companies risk permanently losing valuable patents and trademarks if government renewal deadlines are missed. This platform solves that end-to-end across two clear revenue streams: a flat **$500/month Standard Software Subscription** and transactional **Renewal Service Fees**, while strictly separating platform revenue from pass-through government Patent & Trademark Office (PTO) and local-agent fees.

Core MVP workflows (`BR-01`–`BR-09`) include multi-tenant onboarding, deterministic renewal deadline calculation with human verification, Grant and Receipt PDF attachments, itemized cost quotes, mandatory Finance approval gates, 3-way payment reconciliation, and an Operations exception queue. To reflect real-world complexity, the system simulates three distinct PTO payment channels behind a unified adapter interface: **Instant REST API** (with timeout/idempotency testing), **Bulk CSV/SFTP** (USPTO-style deposit account batches with partial-failure handling), and **Local Foreign Agent** (manual receipts and FX fee-variance handling).

### Architecture & Tech Stack
Built as a **Modular Monolith** targeting **Microsoft Azure / AKS**, the backend uses **.NET 11 (C#)**, **Clean Architecture**, and **Domain-Driven Design (DDD)** across four isolated Bounded Contexts (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) with dedicated **PostgreSQL 16** schemas, **EF Core 11**, Repository + Unit of Work, integer minor-unit `Money` Value Objects, and the **Transactional Outbox** pattern. **MassTransit** provides seamless local-to-cloud parity (**RabbitMQ** and **Azurite** in Docker Compose; **Azure Service Bus Premium** and **Azure Blob Storage** on AKS). The frontend is built with **Angular 22** (Standalone Components and Signal Forms). Automated quality gates include `NetArchTest` architecture fitness tests, Testcontainers integration suites, and a structured **Google Antigravity** 5-stage agentic delivery workflow (`Planner → Builder → Reviewer → QA → Deployer`).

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
Start `Host.Api` in `Development` mode on port `5080` (matching `frontend/src/environments/environment.development.ts`). In `Development`, EF Core 11 migrations (`ops`, `tenancy`) apply automatically on startup:

```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080
```

Verify readiness (checks PostgreSQL and RabbitMQ connectivity):

```bash
curl -s http://localhost:5080/health/ready
```

> **Note:** `/api/v1/*` endpoints require `X-Actor-Id` and `X-Role` headers (plus `X-Tenant-Id` for tenant-scoped queries).

#### 3. Run the Frontend (Angular 22)
In a separate terminal:

```bash
cd frontend
npm install
npm start
```

Open [http://localhost:4200](http://localhost:4200) in your browser. It redirects to `/onboarding` and includes a local dev role-switcher banner for testing role-aware flows.

#### 4. Run Tests
- **Backend** (unit tests, `NetArchTest` architecture tests, and Testcontainers integration tests — requires Docker running):
  ```bash
  cd backend
  dotnet test IpPlatform.slnx
  ```
- **Frontend** (Vitest unit tests):
  ```bash
  cd frontend
  npm test -- --watch=false
  ```

#### 5. Stop Local Infrastructure
```bash
docker compose -f infra/docker-compose.yml down
```
Pass `-v` (`docker compose -f infra/docker-compose.yml down -v`) to also wipe local PostgreSQL, Azurite, and SFTP volumes.



