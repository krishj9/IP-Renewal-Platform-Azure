# IP & Trademark Management Platform — MVP Solution Architecture Document (SAD)

> **Note:** This repository is a **non-commercial reference architecture and learning prototype**, using mocked PTO adapters and mock payment tokens to demonstrate architectural patterns—not a commercial product or competitor offering.

This Solution Architecture Document (SAD) is the technical companion to the **Domain Primer & Plain-English BRD**. It is scoped **strictly to the MVP (`BR-01` through `BR-09`)** and uses proven enterprise patterns—**Domain-Driven Design (DDD)**, **Clean Architecture**, **Repository & Unit of Work**, **Transactional Outbox**, and **Adapter/Strategy**—so the system is clean to build now and easy to evolve later.

---

## 1. Architectural Style & Technology Stack

### Why a Modular Monolith for the MVP?
Rather than starting with 6+ distributed microservices, the MVP is designed as a **Modular Monolith** deployed on **Azure Kubernetes Service (AKS)**. Each business capability lives in an isolated **DDD Bounded Context** with its own PostgreSQL schema and internal interfaces. This gives you microservices-level code cleanliness with zero distributed-transaction headaches—and any module (such as `Renewals & Payments`) can be extracted into a standalone microservice later without rewriting business logic.

### MVP Technology Stack

| Layer | Technology | Role in MVP |
|---|---|---|
| Frontend | **Angular 22** (TypeScript, Signal Forms, Standalone Components) | Role-based SPA for Admin, IP Manager, Finance, and Ops workflows |
| Backend | **.NET 11 (C#)** / ASP.NET Core 11 | Modular Monolith API + Background Workers |
| Architecture Patterns | **Clean Architecture**, **DDD**, **CQRS-lite (MediatR)**, **Repository + UoW** | Enforces separation of business rules from database and cloud plumbing |
| Database | **PostgreSQL 16+** (EF Core 11, Npgsql) | Single database with logical schemas per Bounded Context + `tenant_id` isolation |
| Messaging | **Azure Service Bus (Premium)** in Azure / **RabbitMQ** locally via **MassTransit** | Async payment dispatch, Dead-Letter Queues (DLQ), retries, and local Docker parity |
| File Storage | **Azure Blob Storage** (Local: **Azurite** emulator) | Stores uploaded Grant PDFs and official PTO/Agent Receipt PDFs (`BR-09`) |
| Hosting & Cloud | **Azure Kubernetes Service (AKS)**, Azure Static Web Apps, Azure Key Vault | Containerized deployment with Terraform + Helm |

---

## 2. High-Level MVP System Architecture

```mermaid
flowchart TB
    subgraph Client["Frontend (Azure Static Web Apps / AKS)"]
        ANG["Angular 22 SPA<br/>(Admin | IP Manager | Finance | Ops)"]
    end

    subgraph AKS["Azure Kubernetes Service (AKS)"]
        subgraph Mono["IP Platform Modular Monolith (.NET 11)"]
            API["ASP.NET Core API Layer<br/>(Auth, Tenant & Role Middleware)"]
            BC1["BC1: Tenancy & Billing"]
            BC2["BC2: Portfolio & Docketing"]
            BC3["BC3: Renewals & Payments"]
            BC4["BC4: Audit & Ops"]
            OUTBOX["Transactional Outbox Worker"]
        end

        subgraph Mocks["Mock PTO Simulators (AKS Sandbox / Local Docker)"]
            M1["Mock-API-PTO<br/>(REST API)"]
            M2["Mock-Bulk-PTO<br/>(CSV / SFTP)"]
            M3["Mock-Agent-PTO<br/>(Webhook / Manual)"]
        end
    end

    subgraph Data["Azure Managed Services (Local: Docker Compose)"]
        PG[("PostgreSQL 16+<br/>(Schemas per Bounded Context)")]
        ASB[("Azure Service Bus<br/>(Local: RabbitMQ via MassTransit)")]
        BLOB[("Azure Blob Storage<br/>(Grant & Receipt PDFs)")]
        KV["Azure Key Vault<br/>(Secrets & Mock PGP Keys)"]
    end

    ANG --> API
    API --> BC1 & BC2 & BC3 & BC4
    BC1 & BC2 & BC3 & BC4 --> PG
    BC2 & BC3 --> BLOB
    OUTBOX --> PG
    OUTBOX <--> ASB
    BC3 <--> ASB
    BC3 --> M1 & M2 & M3
    Mono -.-> KV
```

---

## 3. Domain-Driven Design (DDD) & Tactical Patterns

### Bounded Contexts (Mapped to BRD)

| Bounded Context | PostgreSQL Schema | Aggregate Roots | Value Objects | BRD Coverage |
|---|---|---|---|---|
| **Tenancy & Billing** | `tenancy` | `Tenant`, `Subscription`, `SoftwareInvoice` | `Money`, `BillingCycle` | `BR-01`, `BR-08` |
| **Portfolio & Docketing** | `docketing` | `IpAsset`, `DocketEvent`, `DocumentAttachment` | `JurisdictionCode`, `DeadlineWindow`, `RuleVersion` | `BR-02`, `BR-09` |
| **Renewals & Payments** | `payments` | `RenewalOrder`, `PtoTransaction`, `RenewalInvoice` | `Money`, `FeeBreakdown`, `IdempotencyKey` | `BR-03`, `BR-04`, `BR-05`, `BR-06`, `BR-08` |
| **Audit & Operations** | `ops` | `AuditEntry`, `ExceptionTicket` | `ActorContext`, `SlaPriority` | `BR-07`, Golden Rules |

### Clean Architecture Principles (Inside Every Module)

Every Bounded Context strictly enforces **Uncle Bob’s Dependency Rule**: source-code dependencies point **inward only**. Inner circles (`Domain`, `Application`) know nothing about outer circles (`Infrastructure`, `Presentation`).

| Layer | Responsibility | Allowed Dependencies |
|---|---|---|
| **1. Domain** (Innermost) | Aggregate Roots, Entities, Value Objects (`Money`), Domain Events, Business Invariants | **Zero** external frameworks or NuGet packages (pure C# / .NET 11 BCL only) |
| **2. Application** | Use Cases (MediatR Commands & Queries), Validation, DTOs, Port Interfaces (`IRepository<T>`, `IUnitOfWork`, `IPtoPaymentGateway`, `IFileStorageService`) | `Domain` only |
| **3. Infrastructure** | EF Core 11 `DbContext` & Repositories, MassTransit (ASB/RabbitMQ), Azure Blob Storage (`IFileStorageService`), Outbox Worker, 3 Mock PTO Adapters | `Application`, `Domain`, NuGet/Azure SDKs |
| **4. Presentation (Host.Api)** | Thin ASP.NET Core 11 Minimal APIs, Auth/Tenant Middleware, Dependency Injection wiring | `Application`, `Infrastructure` (for DI registration only) |

**Automated Architecture Fitness Tests:** Use `NetArchTest` in the test suite to fail the CI build if `Domain` references EF Core/Infrastructure, or if one Bounded Context directly references another module’s `Domain` or `Infrastructure` (modules communicate only via integration events or explicit Application contracts).

```mermaid
flowchart LR
    API["Presentation / API<br/>(Endpoints, DTOs, Middleware)"] --> APP["Application Layer<br/>(MediatR Commands/Queries, Port Interfaces)"]
    INFRA["Infrastructure Layer<br/>(EF Core Repositories, MassTransit, Mock PTO Adapters)"] --> APP
    APP --> DOM["Domain Layer<br/>(Aggregates, Entities, Value Objects, Domain Events)"]
```

### Core Design Patterns Applied
- **Repository Pattern (`IRepository<T>`):** Abstracts PostgreSQL/EF Core persistence behind domain-centric interfaces (e.g., `IRenewalOrderRepository.GetByIdAsync(id, tenantId)`). Business logic never imports EF Core or SQL.
- **Unit of Work (`IUnitOfWork`):** Ensures that updating an Aggregate (e.g., approving a `RenewalOrder`) and writing its **Outbox Message** + **Audit Entry** commit in a single atomic PostgreSQL transaction.
- **Transactional Outbox Pattern:** Instead of publishing directly to Azure Service Bus inside an HTTP request (which can fail mid-flight), the command writes an `OutboxMessage` row in the same DB transaction. A background worker relays it to MassTransit/ASB with at-least-once delivery.
- **Strategy / Adapter Pattern (`IPtoPaymentGateway`):** All three mock PTOs implement one C# interface:
  - `SubmitPaymentAsync(PtoPaymentRequest req, CancellationToken ct)`
  - `CheckStatusAsync(string idempotencyKey, CancellationToken ct)`
  - `FetchReceiptAsync(string externalRef, CancellationToken ct)`
  A factory (`IPtoGatewayResolver`) routes each payment to `MockApiPtoAdapter`, `MockBulkPtoAdapter`, or `MockAgentPtoAdapter` based on jurisdiction.
- **Value Objects (`Money`):** Encapsulates `long AmountMinorUnits` + `string Currency` with operator overloads so currency mismatches or floating-point rounding bugs are impossible at compile time.

---

## 4. Payment State Machine & Failure Safety

```mermaid
stateDiagram-v2
    [*] --> ESTIMATED : DocketEvent Verified
    ESTIMATED --> INSTRUCTED_PAY : IP Manager clicks Pay
    ESTIMATED --> INSTRUCTED_LAPSE : IP Manager clicks Lapse
    INSTRUCTED_PAY --> APPROVED : Finance Approves
    APPROVED --> DISPATCHED : Outbox -> ASB -> PTO Adapter
    DISPATCHED --> AWAITING_CONFIRMATION : Timeout / Async Batch / Agent Pending
    DISPATCHED --> CONFIRMED_PAID : Sync Receipt Matched
    AWAITING_CONFIRMATION --> CONFIRMED_PAID : Async Receipt Reconciled
    AWAITING_CONFIRMATION --> EXCEPTION : Rejected / Insufficient Funds / Fee Variance
    EXCEPTION --> DISPATCHED : Ops Controlled Retry (New Idempotency Key)
    EXCEPTION --> CONFIRMED_PAID : Ops Manual Receipt Attached
    CONFIRMED_PAID --> [*]
    INSTRUCTED_LAPSE --> [*]
```

### Enforcing the 5 Golden Business Rules in Code
1. **No silent payments:** `ApproveRenewalCommandHandler` rejects any `RenewalOrder` not in `INSTRUCTED_PAY` or lacking `X-Role: FINANCE_APPROVER`.
2. **"Sent" is not "Paid":** Only `ReconcileReceiptCommandHandler` can transition an order to `CONFIRMED_PAID`, which then raises `RenewalConfirmedDomainEvent` to trigger docket rollover and `RenewalInvoice` creation.
3. **Never auto-retry a timeout:** `MockApiPtoAdapter` catches `TimeoutException` / `HttpRequestException` and transitions the transaction to `AWAITING_CONFIRMATION`, scheduling a delayed `CheckPtoStatus` message via ASB/RabbitMQ rather than re-submitting.
4. **Unchangeable history:** An EF Core `SaveChangesInterceptor` automatically captures `before_json` / `after_json` into `ops.audit_entries` (insert-only, no `UPDATE`/`DELETE` permissions).
5. **Honest accounting:** `RenewalInvoice` stores `invoice_line_items` with an explicit `Category` enum (`SUBSCRIPTION`, `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`).

---

## 5. MVP REST API Contract (Mapped to BRD)

All endpoints require `X-Tenant-Id`, `X-Actor-Id`, and `X-Role` headers in the MVP (swappable for Microsoft Entra ID JWTs in production).

| Method & Endpoint | Role | BRD | Description |
|---|---|---|---|
| `POST /api/v1/tenants` | System | BR-01 | Onboard legal entity, activate Standard Plan ($500/mo), issue initial `SoftwareInvoice` |
| `POST /api/v1/assets` | IP Manager | BR-02 | Create patent/trademark and auto-calculate `UNVERIFIED` `DocketEvent`s |
| `POST /api/v1/docket-events/{id}/verify` | IP Manager | BR-02 | Verify deadline and generate `ESTIMATED` `RenewalOrder` with itemized quote |
| `POST /api/v1/renewals/{id}/instruct` | IP Manager | BR-03 | Record `PAY` or `LAPSE` instruction |
| `POST /api/v1/renewals/{id}/approve` | Finance | BR-04 | Approve payment and enqueue dispatch via Transactional Outbox |
| `POST /api/v1/ops/exceptions/{id}/resolve` | Ops | BR-07 | Attach manual agent receipt, approve fee variance, or trigger controlled retry |
| `GET /api/v1/invoices` | Finance / Admin | BR-08 | List `SOFTWARE` and `RENEWAL` invoices with pass-through vs. revenue breakdown |
| `POST /api/v1/documents` | IP Manager / Ops | BR-09 | Upload Grant PDF or manual Agent Receipt PDF to Blob Storage; returns `document_id` + SHA-256 hash |
| `GET /api/v1/documents/{id}/download` | All Tenant Roles | BR-09 | Stream PDF or return short-lived SAS URL after verifying `tenant_id` isolation |
| `POST /api/v1/mocks/pto/{channel}/mode` | Dev / QA | BR-05 | Toggle `simulate_mode` (`SUCCESS`, `TIMEOUT`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE`) |

---

## 6. Recommended Solution Folder Structure

```text
ip-platform/
├── frontend/                          # Angular 22 Workspace
│   └── src/app/
│       ├── core/                      # Auth/Tenant interceptors, API clients
│       ├── features/
│       │   ├── onboarding/            # Tenant signup & Standard Plan billing
│       │   ├── portfolio/             # Assets & Docket verification
│       │   ├── renewals/              # Quotes, Pay/Lapse, Finance approval
│       │   └── ops/                   # Exception queue & Mock PTO controls
├── backend/                           # .NET 11 Modular Monolith (Clean Architecture)
│   ├── src/
│   │   ├── BuildingBlocks/            # Shared Kernel (Money, Entity, IRepository, Outbox)
│   │   ├── Modules/
│   │   │   ├── Tenancy/               # Domain | Application | Infrastructure
│   │   │   ├── Docketing/             # Domain | Application | Infrastructure
│   │   │   ├── Payments/              # Domain | Application | Infrastructure (+ 3 Mock Adapters)
│   │   │   └── OpsAudit/              # Domain | Application | Infrastructure
│   │   └── Host.Api/                  # Composition Root, DI, Middleware, MassTransit setup
│   └── tests/                         # Unit (Domain), ArchTests (NetArchTest), Integration (Testcontainers)
├── infra/
│   ├── docker-compose.yml             # Local Dev: PostgreSQL + RabbitMQ + Mock SFTP
│   ├── terraform/                     # Azure: AKS, PG Flexible Server, ASB, Key Vault
│   └── helm/                          # Kubernetes manifests for AKS deployment
```

---

## 7. Local Development vs. Azure/AKS Deployment Parity

| Concern | Local Dev (Docker Compose) | Azure / AKS (Staging & Prod) |
|---|---|---|
| Database | `postgres:16` container | Azure Database for PostgreSQL Flexible Server |
| Message Broker | `rabbitmq:3-management` container (via MassTransit) | Azure Service Bus Premium (via MassTransit — config swap only) |
| File Storage | `mcr.microsoft.com/azure-storage/azurite` container | Azure Blob Storage (Private Container + SAS URLs) |
| Bulk SFTP Mock | `atmoz/sftp` container | Azure Blob Storage SFTP (or `atmoz/sftp` in AKS `sandbox` namespace) |
| Secrets | `.NET User Secrets` / `.env` | Azure Key Vault + AKS Workload Identity |
| Scaling | Single container | AKS Horizontal Pod Autoscaler + KEDA (scaled on ASB queue depth) |
