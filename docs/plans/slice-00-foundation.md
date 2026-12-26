# Vertical Slice Plan — Slice 0 (Foundation & Infrastructure)

> [!NOTE]
> **Recreated as-built plan**: Reconstructed from the implemented repository files (`BuildingBlocks`, `OpsAudit`, `Host.Api`, `infra/`, and `frontend/src/app/core/`) because the original Slice 0 planning output was not saved to disk.

## Slice ID & BRD Mapping
- **Slice**: `Slice 0: Modular Monolith Foundation, Immutable Audit & Local/AKS Parity`
- **BRD IDs**: Cross-cutting foundation supporting `BR-01`–`BR-09` (specifically enforces **Golden Rule: Unchangeable History** and multi-tenant isolation baseline).
- **Bounded Context**: Shared `BuildingBlocks` + `OpsAudit` (`ops` PostgreSQL schema) + `Host.Api` composition root + local/Azure infrastructure.
- **Status**: **COMPLETED** (in place prior to Slice 2).

---

## 1. Domain Layer (Pure .NET 11)

### `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Domain/`
*(Zero external NuGet or framework dependencies — pure .NET 11 BCL only.)*
- `Entity.cs` — base `Entity<TId>` with `RaiseDomainEvent` / `ClearDomainEvents` and `DomainEvents`.
- `AggregateRoot.cs` — base `AggregateRoot<TId> : Entity<TId>`.
- `IDomainEvent.cs` — domain event marker interface.
- `DomainException.cs` — typed exception carrying `Code`, `Message`, and `HttpStatusCode`.
- `Money.cs` — immutable Value Object backed strictly by `long AmountMinorUnits` + 3-letter uppercase `Currency` (`FromMinorUnits`, `Usd`, `Zero`, `Multiply`, `+`, `-`, currency-mismatch and negative-result guards).
- `Roles.cs` — canonical role constants (`SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS`) and `Roles.All`.

### `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Domain/`
- `Aggregates/AuditEntry.cs` (`AggregateRoot<Guid>`) — insert-only immutable audit entry (`TenantId`, `ActorContext`, `Action`, `EntityType`, `EntityId`, `BeforeJson?`, `AfterJson`, `Reason?`, `CorrelationId`, `OccurredAtUtc`). No mutator methods exist by design.
- `ValueObjects/ActorContext.cs` — encapsulates `ActorId` and `Role`.

### Invariants / Rules Enforced
1. `BuildingBlocks.Domain` has zero external assembly dependencies.
2. Zero `float` / `double` properties in Domain and Application layers.
3. `ops.audit_entries` is strictly insert-only at both Domain level (no mutators) and PostgreSQL level (trigger rejecting `UPDATE`/`DELETE`).

---

## 2. Application Layer (Use Cases & Ports)

### `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Application/`
- `Abstractions/CoreAbstractions.cs`:
  - `IRepository<TAggregate, in TId>` (`GetByIdAsync(id, tenantId, ct)`, `AddAsync`)
  - `IUnitOfWork` (`SaveChangesAsync`)
  - `IRequestContext` (`TenantId`, `ActorId`, `Role`, `CorrelationId`)
  - `IIntegrationEvent` (`EventId`, `TenantId`, `OccurredAtUtc`)
  - `IOutboxWriter` (`EnqueueAsync`)
- `Abstractions/IAuditEntryWriter.cs` — cross-module contract (`WriteAsync(connection, transaction, entries, ct)`) so any module can write `ops.audit_entries` inside its own active DB transaction without referencing `OpsAudit.Infrastructure`.
- `Models/AuditWriteRequest.cs` — transport record for audit inserts.

### `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Application/`
- `Ports/IAuditEntryRepository.cs`
- `Dtos/AuditEntryDto.cs`

---

## 3. Infrastructure, API & Cloud Parity

### `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Infrastructure/`
- `Persistence/OutboxMessage.cs` — shared transactional outbox entity (`Id`, `TenantId`, `EventType`, `PayloadJson`, `OccurredAtUtc`, `ProcessedAtUtc`, `RetryCount`, `Error`).
- `Persistence/UnitOfWorkBase.cs` — base implementation of `IUnitOfWork` + `IOutboxWriter`; wraps `SaveChangesAsync` in an explicit transaction when none is active.
- `Persistence/AuditSaveChangesInterceptor.cs` — EF Core `SaveChangesInterceptor` that captures `before_json` / `after_json` snapshots in `SavingChangesAsync` and invokes `IAuditEntryWriter.WriteAsync(...)` inside the same active DB transaction in `SavedChangesAsync`.

### `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Infrastructure/`
- `OpsAuditModuleExtensions.cs` — registers `OpsAuditDbContext`, `IAuditEntryRepository`, and `IAuditEntryWriter` (`SqlAuditEntryWriter`).
- `Persistence/OpsAuditDbContext.cs` (`ops` schema) + `OpsAuditDbContextFactory.cs` + `SqlAuditEntryWriter.cs`.
- `Persistence/Migrations/20261225172118_InitialOpsAudit.cs`:

| Table | Columns & Types | Constraints / Indexes / Triggers |
|---|---|---|
| `ops.audit_entries` | `id` (`uuid` PK), `tenant_id` (`uuid`), `actor_id` (`varchar(120)`), `actor_role` (`varchar(40)`), `action` (`varchar(80)`), `entity_type` (`varchar(100)`), `entity_id` (`varchar(100)`), `before_json` (`jsonb` NULL), `after_json` (`jsonb`), `reason` (`varchar(500)` NULL), `correlation_id` (`varchar(100)`), `occurred_at_utc` (`timestamptz`) | `ix_audit_entries_tenant_id`; `ix_audit_entries_tenant_occurred` `(tenant_id, occurred_at_utc DESC)`; PL/pgSQL trigger `trg_audit_entries_immutable` calling `ops.prevent_audit_mutation()` on `BEFORE UPDATE OR DELETE` |

### `backend/src/Host.Api/`
- `Program.cs` — composition root, MassTransit (RabbitMQ locally), health checks, CORS (`http://localhost:4200`), optional startup migrations (`Database:ApplyMigrationsOnStartup`).
- `Middleware/RequestContextMiddleware.cs` — enforces `X-Actor-Id` and valid `X-Role` on `/api/*`, parses optional UUID `X-Tenant-Id`, attaches `X-Correlation-Id`.
- `Middleware/ExceptionHandlingMiddleware.cs` — maps `DomainException` and Postgres `UniqueViolation` (`409`) to RFC 7807 `ProblemDetails`.
- `HealthChecks/ReadinessHealthChecks.cs` — `PostgresHealthCheck`, `MassTransitHealthCheck`.
- `Endpoints/HealthEndpoints.cs` — `GET /health/live` and `GET /health/ready`.
- `Dockerfile`, `appsettings.json`, `appsettings.Development.json`.
- `backend/Directory.Build.props` — `net11.0`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `LangVersion=preview`.
- `backend/dotnet-tools.json` — local `dotnet-ef` `11.0.1`.

### Local & Azure/AKS Infrastructure (`infra/`)
- `infra/docker-compose.yml` & `infra/.env.example`:
  - `postgres:16-alpine` (`5432`)
  - `rabbitmq:3-management-alpine` (`5672` AMQP, `15672` UI)
  - `mcr.microsoft.com/azure-storage/azurite:latest` (`10000` Blob, `10001` Queue, `10002` Table)
  - `atmoz/sftp:latest` (`2222` `/upload`)
- `infra/terraform/` (`main.tf`, `variables.tf`, `outputs.tf`, `versions.tf`, `environments/staging.tfvars`):
  - Resource Group, VNet + subnets (`aks`, `postgres`, `private_endpoints`), Private DNS Zones, ACR, AKS + Workload Identity (`azurerm_user_assigned_identity` + federated credential), PostgreSQL Flexible Server, Service Bus Namespace + `renewals_dispatch` queue + Private Endpoint, Storage Account + `documents` container + Private Endpoint, Key Vault + Private Endpoint + secret `db_connection_string`.
- `infra/helm/ip-platform/` (`Chart.yaml`, `values.yaml`, `api-deployment.yaml`, `web-deployment.yaml`, `ingress.yaml`, `keda-scaledobject.yaml`, `secretproviderclass.yaml`, `serviceaccount.yaml`, `_helpers.tpl`).
- `infra/scripts/deploy-azure.sh`.

---

## 4. Angular 22 Shared Core (`frontend/src/app/core/`)
- `models/auth.models.ts` — `UserRole`, `USER_ROLES`, `DevSessionState`.
- `services/session-context.service.ts` — Signal-based session state persisted to `localStorage` (`ip_platform_dev_session`).
- `interceptors/tenant-context.interceptor.ts` — attaches `X-Actor-Id`, `X-Role`, and `X-Tenant-Id` to all `/api/v1/` requests.
- `components/dev-role-switcher.component.ts` — local dev banner (`environment.devMode`).
- `pipes/money.pipe.ts` — formats integer minor units via `Intl.NumberFormat` (no client float math).
- `frontend/Dockerfile` & `frontend/nginx.conf`.

---

## 5. Verification & Exit Gate
- **Unit Tests** (`backend/tests/IpPlatform.Tenancy.UnitTests/MoneyTests.cs`): `Money` arithmetic, currency-mismatch, negative-result, and ISO currency validation.
- **Architecture Fitness Tests** (`backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs`): `NetArchTest` rules verifying `BuildingBlocks.Domain` has zero external deps, Domain/Application isolation, module boundaries, and zero `float`/`double` properties.
- **Integration Tests** (`backend/tests/IpPlatform.IntegrationTests/`):
  - `IntegrationTestFixture.cs` (Testcontainers `postgres:16-alpine` + `rabbitmq:3-management-alpine` + `ThrowingAuditEntryWriter` helper).
  - `SliceOneIntegrationTests.HealthEndpoints_ReturnOkWhenPostgresAndRabbitMqAreReady`.
  - `SliceOneIntegrationTests.AuditEntries_RejectUpdateAndDeleteViaDatabaseTrigger`.
