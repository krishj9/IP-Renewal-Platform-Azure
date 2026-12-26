# Vertical Slice Plan — Slice 1 (`BR-01` + `BR-08`: Tenancy & Billing)

> [!NOTE]
> **Recreated as-built plan**: Reconstructed from the implemented repository files (`Modules/Tenancy/`, `TenancyEndpoints.cs`, `features/onboarding/`, and `SliceOneIntegrationTests.cs`) because the original Slice 1 planning output was not saved to disk.

## Slice ID & BRD Mapping
- **Slice**: `Slice 1: Tenant Onboarding, Standard Plan Subscription & Software Invoices`
- **BRD IDs**: `BR-01` (Software Subscription — $500/mo Standard Plan), `BR-08` (Separated Client Invoicing)
- **Bounded Context**: `Tenancy` (`tenancy` PostgreSQL schema), writing immutable audit records into `ops.audit_entries` via `IAuditEntryWriter` + `AuditSaveChangesInterceptor`.
- **Status**: **COMPLETED** (in place prior to Slice 2).

---

## 1. Domain Layer (Pure .NET 11)

**Project**: `backend/src/Modules/Tenancy/IpPlatform.Modules.Tenancy.Domain/`
*(Depends only on `IpPlatform.BuildingBlocks.Domain`; zero external NuGet packages.)*

### Files
- `Enums/TenancyEnums.cs`
  - `PlanTier`: `STANDARD`
  - `TenantStatus`: `ACTIVE`
  - `SubscriptionStatus`: `ACTIVE`
  - `InvoiceType`: `SOFTWARE`, `RENEWAL`
  - `InvoiceStatus`: `ISSUED`, `PAID`, `VOID`
  - `InvoiceLineCategory`: `SUBSCRIPTION`, `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`
- `ValueObjects/BillingCycle.cs` — `PeriodStart`, `PeriodEnd` (`BillingCycle.MonthlyFrom(nowUtc)`).
- `ValueObjects/PaymentMethodSummary.cs` — `Brand`, `Last4`, `ExternalToken`.
- `Aggregates/Tenant.cs` (`AggregateRoot<Guid>`) — `LegalName`, `AdminFullName`, `BillingEmail`, `CountryCode`, `Status`, `CreatedAtUtc`; factory `Tenant.Onboard(...)`.
- `Aggregates/Subscription.cs` (`AggregateRoot<Guid>`) — `StandardPlanMonthlyMinorUnits = 50_000L` (\$500.00 `USD`), `TenantId`, `PlanTier`, `Status`, `MonthlyFee` (`Money`), `BillingCycle`, `PaymentMethod`, `StartedAtUtc`; factory `Subscription.ActivateStandardPlan(...)`.
- `Aggregates/SoftwareInvoice.cs` (`AggregateRoot<Guid>`) — `TenantId`, `SubscriptionId`, `InvoiceNumber`, `InvoiceType` (`SOFTWARE`), `Status` (`ISSUED`), `TotalAmount` (`Money`), `IssuedAtUtc`, `DueAtUtc`, `LineItems`; factory `SoftwareInvoice.IssueForSubscription(...)`.
- `Entities/InvoiceLineItem.cs` — `TenantId`, `InvoiceId`, `Category` (`SUBSCRIPTION`), `Description`, `Quantity`, `UnitAmount` (`Money`), `LineTotal` (`Money`).
- `Events/TenancyDomainEvents.cs` — domain events for tenancy onboarding.

### Invariants / Rules Enforced
1. Standard Plan is fixed at `50_000L` minor units (`USD`) — represented strictly with `Money` Value Object.
2. One `ACTIVE` subscription per tenant (enforced via filtered unique index `ux_subscriptions_tenant_active`).
3. Case-insensitive unique tenant legal name (enforced via repository check + unique functional index `ux_tenants_legal_name_lower`).
4. `SUBSCRIPTION` revenue line item category is explicitly separated from `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, and `PASS_THROUGH_AGENT_FEE`.

---

## 2. Application Layer (Use Cases & Ports)

**Project**: `backend/src/Modules/Tenancy/IpPlatform.Modules.Tenancy.Application/`
*(Depends only on `BuildingBlocks.Domain`, `BuildingBlocks.Application`, `Tenancy.Domain`, `MediatR`, `FluentValidation`.)*

### Files
- `TenancyApplicationMarker.cs`
- `Ports/TenancyPorts.cs`
  - `ITenantRepository : IRepository<Tenant, Guid>` (+ `ExistsByLegalNameAsync`)
  - `ISubscriptionRepository : IRepository<Subscription, Guid>` (+ `GetActiveByTenantAsync`)
  - `ISoftwareInvoiceRepository : IRepository<SoftwareInvoice, Guid>` (+ `ListByTenantAsync`)
  - `ITenancyUnitOfWork : IUnitOfWork, IOutboxWriter`
- `Dtos/TenancyDtos.cs` — `OnboardTenantResultDto`, `InvoiceDto`, `InvoiceLineItemDto`.
- `IntegrationEvents/TenantOnboardedIntegrationEvent.cs` (`IIntegrationEvent`) — `EventId`, `TenantId`, `LegalName`, `BillingEmail`, `SubscriptionId`, `PlanTier`, `InitialInvoiceId`, `InitialInvoiceNumber`, `MonthlyAmountMinorUnits`, `Currency`, `OccurredAtUtc`.
- `Commands/OnboardTenant/OnboardTenantCommand.cs` + `OnboardTenantCommandHandler.cs`
  - Restricted strictly to `X-Role: SYSTEM` (`403` otherwise).
  - Validates input with `FluentValidation` (`400` on invalid).
  - Rejects duplicate `LegalName` (case-insensitive) with `409 Conflict`.
  - Creates `Tenant`, activates `STANDARD` `Subscription`, issues initial `SOFTWARE` `SoftwareInvoice`, enqueues `TenantOnboardedIntegrationEvent` into `tenancy.outbox_messages`, and commits atomically with `ops.audit_entries` (`TENANT_ONBOARDED`, `SUBSCRIPTION_ACTIVATED`, `SOFTWARE_INVOICE_ISSUED`).
- `Queries/GetInvoices/GetInvoicesQuery.cs`
  - Requires valid `X-Tenant-Id` (`400` if missing).
  - Allowed roles: `COMPANY_ADMIN`, `FINANCE_APPROVER` (`403` otherwise).
  - Optional `?type=SOFTWARE|RENEWAL` filter (`400` on invalid enum value).
  - Returns strictly tenant-scoped `InvoiceDto[]` with line items.

---

## 3. Infrastructure & API

**Project**: `backend/src/Modules/Tenancy/IpPlatform.Modules.Tenancy.Infrastructure/`
- `TenancyModuleExtensions.cs` — registers `TenancyDbContext` with `AuditSaveChangesInterceptor`, repositories, and `TenancyUnitOfWork`.
- `Persistence/TenancyDbContext.cs` (`tenancy` schema, fail-closed `HasQueryFilter` on `Subscription`, `SoftwareInvoice`, `InvoiceLineItem`, `OutboxMessage`).
- `Persistence/TenancyDbContextFactory.cs`, `TenancyUnitOfWork.cs`, `Configurations/TenancyConfigurations.cs`, `Repositories/TenancyRepositories.cs`.
- `Persistence/Migrations/20261225172119_InitialTenancy.cs`:

| Table | Columns & Types | Constraints / Indexes |
|---|---|---|
| `tenancy.tenants` | `id` (`uuid` PK), `legal_name` (`varchar(200)`), `admin_full_name` (`varchar(150)`), `billing_email` (`varchar(254)`), `country_code` (`char(2)`), `status` (`varchar(32)`), `created_at_utc` (`timestamptz`) | `ix_tenants_legal_name`; `ux_tenants_legal_name_lower` UNIQUE `(lower(legal_name))` |
| `tenancy.subscriptions` | `id` (`uuid` PK), `tenant_id` (`uuid` FK → `tenants.id`), `plan_tier` (`varchar(32)`), `status` (`varchar(32)`), `monthly_amount_minor_units` (`bigint`), `currency` (`char(3)`), `period_start` (`date`), `period_end` (`date`), `payment_method_brand` (`varchar(32)`), `payment_method_last4` (`char(4)`), `payment_method_token` (`varchar(128)`), `started_at_utc` (`timestamptz`) | `ix_subscriptions_tenant_id`; `ux_subscriptions_tenant_active` UNIQUE `(tenant_id) WHERE status = 'ACTIVE'`; `ck_subscriptions_monthly_amount_positive`; `ck_subscriptions_period_valid` |
| `tenancy.software_invoices` | `id` (`uuid` PK), `tenant_id` (`uuid` FK → `tenants.id`), `subscription_id` (`uuid` FK → `subscriptions.id`), `invoice_number` (`varchar(40)`), `invoice_type` (`varchar(24)`), `status` (`varchar(24)`), `total_amount_minor_units` (`bigint`), `currency` (`char(3)`), `issued_at_utc` (`timestamptz`), `due_at_utc` (`timestamptz`) | `ix_software_invoices_tenant_id`; `ux_software_invoices_number` UNIQUE `(invoice_number)`; `ck_software_invoices_total_non_negative` |
| `tenancy.invoice_line_items` | `id` (`uuid` PK), `tenant_id` (`uuid`), `invoice_id` (`uuid` FK → `software_invoices.id` CASCADE), `category` (`varchar(40)`), `description` (`varchar(300)`), `quantity` (`int`), `unit_amount_minor_units` (`bigint`), `currency` (`char(3)`), `line_total_minor_units` (`bigint`), `line_total_currency` (`char(3)`) | `ix_invoice_line_items_tenant_id`; `ix_invoice_line_items_invoice_id`; `ck_invoice_line_items_quantity_positive`; `ck_invoice_line_items_unit_non_negative`; `ck_invoice_line_items_total_non_negative` |
| `tenancy.outbox_messages` | `id` (`uuid` PK), `tenant_id` (`uuid`), `event_type` (`varchar(200)`), `payload_json` (`jsonb`), `occurred_at_utc` (`timestamptz`), `processed_at_utc` (`timestamptz` NULL), `retry_count` (`int` DEFAULT 0), `error` (`text` NULL) | `ix_outbox_messages_tenant_id`; partial index `ix_outbox_messages_unprocessed` (`processed_at_utc IS NULL`) |

### REST Endpoints (`backend/src/Host.Api/Endpoints/TenancyEndpoints.cs`)
| Method & Route | Allowed Role(s) | Request / Response |
|---|---|---|
| `POST /api/v1/tenants` | `SYSTEM` | `OnboardTenantRequest` → `201 Created` (`OnboardTenantResultDto`); `400` validation; `403` wrong role; `409` duplicate legal name |
| `GET /api/v1/invoices` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | Optional `?type=SOFTWARE\|RENEWAL` → `200 OK` (`InvoiceDto[]`); `400` missing tenant / bad type; `403` wrong role |

---

## 4. Angular 22 UI
- `frontend/src/app/core/models/tenancy.models.ts` — strict TypeScript DTOs & `ProblemDetailsError`.
- `frontend/src/app/core/services/tenancy-api.service.ts` — typed `HttpClient` calls for `POST /api/v1/tenants` and `GET /api/v1/invoices`.
- `frontend/src/app/features/onboarding/onboarding.routes.ts` — lazy route for `/onboarding`.
- `frontend/src/app/features/onboarding/onboarding-page.component.ts` — Standalone Component using Signals, Signal Forms (`@angular/forms/signals`), and `MoneyPipe` displaying the \$500/month Standard Plan, tenant onboarding form, and isolated software invoices list.

---

## 5. Verification & Exit Gate
- **Unit Tests** (`backend/tests/IpPlatform.Tenancy.UnitTests/TenantOnboardingDomainTests.cs`): `Tenant`, `Subscription` (\$500/mo `STANDARD`), `SoftwareInvoice`, and `InvoiceLineItem` invariants.
- **Integration Tests** (`backend/tests/IpPlatform.IntegrationTests/SliceOneIntegrationTests.cs`):
  - `OnboardTenant_CreatesTenantSubscriptionInvoiceOutboxAndAuditEntriesAtomically`
  - `OnboardTenant_RejectsNonSystemRoleAndDuplicateLegalName`
  - `OnboardTenant_RollsBackAllTenancyRowsWhenAuditWriteFails`
  - `GetInvoices_EnforcesStrictTenantIsolationAndRoleChecks`
  - `AuditEntries_RejectUpdateAndDeleteViaDatabaseTrigger`
- **Architecture Tests** (`backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs`): `Tenancy` layer & cross-module isolation rules.
- **Frontend Tests**: `frontend/src/app/app.spec.ts` (Vitest).
