# Low-Level Design (LLD): Core Modular Monolith (As-Built — Slices 0–3 & 5–8)

> [!NOTE]
> **Reference Architecture Disclaimer:** This repository and documentation describe a **non-commercial educational and reference architecture prototype** modeled on the IP & trademark renewal domain. All Patent & Trademark Office (PTO) integrations, payment processor tokens, SFTP bank feeds, NACHA batches, Positive Pay files, and BAI2 statements are simulated for engineering demonstration. Nothing in this repository is a commercial SaaS product or competitor to businesses operating in the IP management or treasury domains.

---

## Document Scope

This document is the **As-Built Low-Level Design (LLD)** for the currently implemented `.NET 11` + `Angular 22` Modular Monolith (`Slices 0–3` and `Slices 5–8`, covering `BR-01` through `BR-09`, Credit Card/ACH REST rails, 94-byte NACHA & Virtual Card PGP SFTP batches, Positive Pay cutoff controls, and ANSI X9 BAI2 3-way cash reconciliation, verified by 137 automated tests).

- **Future-State Payment Rails & Bank Reconciliation Specification:** See [SPEC-payment-rails-and-reconciliation.md](SPEC-payment-rails-and-reconciliation.md) for the planned Credit Card, ACH/NACHA, Virtual Card SFTP, Positive Pay, and BAI2 3-way cash reconciliation architecture.
- **Vertical-Slice Delivery Plans:** See `docs/plans/slice-00-foundation.md` through `docs/plans/slice-08-bai2-three-way-reconciliation.md`.

### Non-Negotiable Architectural & Financial Invariants (Enforced Across All Sections)

1. **Tenant Isolation (`tenant_id` Everywhere):** Every tenant-owned table includes `tenant_id uuid NOT NULL`, every repository query filters by `tenant_id`, and every EF Core `DbContext` applies fail-closed global query filters (`_requestContext.TenantId.HasValue && e.TenantId == _requestContext.TenantId.Value`).
2. **Integer Minor Units Only (`Money`):** All monetary quantities use `IpPlatform.BuildingBlocks.Domain.Money` (`long AmountMinorUnits`, `string Currency`). `float` and `double` properties are banned across all Domain and Application assemblies by `DependencyRuleTests.DomainAndApplication_DoNotExposeFloatOrDoubleProperties`.
3. **Golden Rule #1 — No Silent Payments:** Outbound PTO or bank disbursement is rejected unless `IP_MANAGER` explicitly recorded `INSTRUCTED_PAY` **and** `FINANCE_APPROVER` explicitly transitioned the order to `APPROVED`.
4. **Golden Rule #2 — "Sent" Is Not "Paid":** Synchronous HTTP `200`/`202` responses or SFTP file drops never mark an obligation `CONFIRMED_PAID`. Finality requires verified counterparty receipt (`ReconcileReceiptCommand`) and, in target treasury state (Section 3.2), 3-way BAI2 cash settlement matching.
5. **Golden Rule #3 — Never Auto-Retry Timeouts:** Network timeouts (`TimeoutException`, HTTP `408`/`504`, missing SFTP ack) transition the transaction to `AWAITING_CONFIRMATION` (never blind re-submission) and trigger read-only status inquiry or Platform Ops triage. Controlled retries explicitly increment `AttemptCount` and mint a new `IdempotencyKey` (`{orderId:N}:{attempt}`).
6. **Golden Rule #4 — Immutable Audit History:** `AuditSaveChangesInterceptor` captures `before_json` and `after_json` snapshots inside the caller's PostgreSQL transaction into `ops.audit_entries`, where trigger `trg_audit_entries_immutable` blocks `UPDATE` and `DELETE` at the database engine layer.
7. **Golden Rule #5 — Honest Accounting Separation:** Software subscription fees (`SUBSCRIPTION` on `tenancy.software_invoices`) are strictly separated from transactional renewal invoices (`payments.renewal_invoices`), which itemize `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE`.

---

---

## 1. System & Module Low-Level Design (`[IMPLEMENTED]`)

### 1.1 Solution Topology & Clean Architecture Dependency Graph

The backend solution (`backend/IpPlatform.slnx`) comprises **21 `.NET 11` projects** (`16` source projects + `5` test projects) compiled as a **Modular Monolith** hosted by `IpPlatform.Host.Api`. Cross-module assembly references are prohibited across all four Bounded Contexts (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) and verified on every build by 30 fitness tests in `backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs`.

```mermaid
flowchart TB
    subgraph Host["Presentation & Composition Root (backend/src/Host.Api)"]
        API["IpPlatform.Host.Api<br/>Minimal APIs + Middleware + OutboxRelayWorker"]
    end

    subgraph Modules["4 Isolated Bounded Contexts (Zero Cross-Module References)"]
        direction LR
        subgraph Tenancy["Tenancy Module (schema: tenancy)"]
            TI["Tenancy.Infrastructure"] --> TA["Tenancy.Application"] --> TD["Tenancy.Domain"]
        end
        subgraph Docketing["Docketing Module (schema: docketing)"]
            DI["Docketing.Infrastructure"] --> DA["Docketing.Application"] --> DD["Docketing.Domain"]
        end
        subgraph Payments["Payments Module (schema: payments)"]
            PI["Payments.Infrastructure"] --> PA["Payments.Application"] --> PD["Payments.Domain"]
        end
        subgraph OpsAudit["OpsAudit Module (schema: ops)"]
            OI["OpsAudit.Infrastructure"] --> OA["OpsAudit.Application"] --> OD["OpsAudit.Domain"]
        end
    end

    subgraph BB["Shared Kernel (backend/src/BuildingBlocks)"]
        BBI["BuildingBlocks.Infrastructure<br/>OutboxMessage, UnitOfWorkBase, AuditSaveChangesInterceptor"]
        BBA["BuildingBlocks.Application<br/>IRepository, IUnitOfWork, IRequestContext, IFileStorageService, IntegrationEvents"]
        BBD["BuildingBlocks.Domain (Zero NuGet Deps)<br/>Entity, AggregateRoot, Money, DomainException, Roles"]
        BBI --> BBA --> BBD
    end

    API --> TI & DI & PI & OI
    API --> TA & DA & PA & OA
    TI & DI & PI & OI --> BBI
    TA & DA & PA & OA --> BBA
    TD & DD & PD & OD --> BBD
```

#### Shared `BuildingBlocks` Inventory (`[IMPLEMENTED]`)

| Layer & Project | File Path | Types & Responsibilities |
| :--- | :--- | :--- |
| **`BuildingBlocks.Domain`** *(0 NuGet deps)* | `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Domain/Entity.cs` | `Entity<TId>` base class with `IReadOnlyCollection<IDomainEvent> DomainEvents`, `RaiseDomainEvent(IDomainEvent)`, `ClearDomainEvents()`. |
| **`BuildingBlocks.Domain`** | `.../AggregateRoot.cs` | `AggregateRoot<TId> : Entity<TId>` marker base for transaction consistency roots. |
| **`BuildingBlocks.Domain`** | `.../Money.cs` | `sealed record Money` (`long AmountMinorUnits`, `string Currency`), `FromMinorUnits`, `Usd`, `Zero`, `Multiply(int)`, `+`, `-`, currency-mismatch & `checked` overflow guards. |
| **`BuildingBlocks.Domain`** | `.../DomainException.cs` | `DomainException(string Code, string Message, int HttpStatusCode = 400)` mapped to RFC 7807 `ProblemDetails` by `ExceptionHandlingMiddleware`. |
| **`BuildingBlocks.Domain`** | `.../Roles.cs` | Constants `SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS` (normalizes `OPS_ADMIN` -> `PLATFORM_OPS` in `RequestContextMiddleware`). |
| **`BuildingBlocks.Application`** | `.../Abstractions/CoreAbstractions.cs` | `IRequestContext` (`TenantId`, `ActorId`, `Role`, `CorrelationId`), `IRequestContextSetter`, `IIntegrationEvent`, `IOutboxWriter`, `IUnitOfWork`, `IRepository<TAggregate, TId>`. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IAuditEntryWriter.cs` | `IAuditEntryWriter.WriteAsync(DbConnection, DbTransaction?, IReadOnlyList<AuditWriteRequest>, CancellationToken)` for same-transaction cross-schema audit inserts. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IFileStorageService.cs` | `IFileStorageService` (`UploadAsync`, `DownloadAsync`, `ExistsAsync`) + `IDocumentAttachmentRecorder` cross-module contract for storing generated Receipt PDFs. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IExceptionTicketService.cs` | `IExceptionTicketService` (`CreateAsync`, `GetByIdAsync`, `ResolveAsync`) + `ExceptionTicketSummary` DTO allowing `Payments` to open/close `ops.exception_tickets` without referencing `OpsAudit`. |
| **`BuildingBlocks.Application`** | `.../IntegrationEvents/PlatformIntegrationEvents.cs` | 5 immutable integration event records (`DocketEventVerifiedIntegrationEvent`, `RenewalApprovedIntegrationEvent`, `CheckPtoStatusIntegrationEvent`, `RenewalConfirmedIntegrationEvent`, `PaymentExceptionRaisedIntegrationEvent`). |
| **`BuildingBlocks.Infrastructure`** | `.../Persistence/UnitOfWorkBase.cs` | `UnitOfWorkBase<TContext>` wrapping `SaveChangesAsync` in an explicit `BeginTransactionAsync` when uncommitted work spans aggregate persistence + `AuditSaveChangesInterceptor` SQL writes. |
| **`BuildingBlocks.Infrastructure`** | `.../Persistence/AuditSaveChangesInterceptor.cs` | EF Core `SaveChangesInterceptor` serializing scalar, complex, and owned properties into `before_json` / `after_json` and writing deterministic action codes (`DOCKET_EVENT_VERIFIED`, `RENEWAL_APPROVED`, `RENEWAL_CONFIRMED_PAID`, etc.) via `IAuditEntryWriter`. |
| **`BuildingBlocks.Infrastructure`** | `.../Persistence/OutboxMessage.cs` | Per-schema Transactional Outbox entity (`id`, `tenant_id`, `event_type`, `payload_json`, `occurred_at_utc`, `processed_at_utc`, `retry_count`, `error`). |

---

### 1.2 Domain Model Class Diagrams Across All 4 Bounded Contexts (`[IMPLEMENTED]`)

#### A. `Tenancy` (`BR-01`, `BR-08`) & `OpsAudit` (`BR-07`, Audit) Domain Class Diagram

```mermaid
classDiagram
    class AggregateRoot~TId~ {
        <<abstract>>
        +TId Id
        +IReadOnlyCollection~IDomainEvent~ DomainEvents
        #RaiseDomainEvent(IDomainEvent domainEvent)
        +ClearDomainEvents()
    }

    class Money {
        <<ValueObject>>
        +long AmountMinorUnits
        +string Currency
        +FromMinorUnits(long amountMinorUnits, string currency)$ Money
        +Usd(long amountMinorUnits)$ Money
        +Zero(string currency)$ Money
        +Multiply(int quantity) Money
    }

    class Tenant {
        <<AggregateRoot>>
        +Guid Id
        +string LegalName
        +string AdminFullName
        +string BillingEmail
        +string CountryCode
        +TenantStatus Status
        +DateTimeOffset CreatedAtUtc
        +Onboard(string legalName, string adminName, string email, string country, DateTimeOffset nowUtc)$ Tenant
    }

    class Subscription {
        <<AggregateRoot>>
        +long StandardPlanMonthlyMinorUnits = 50000$
        +Guid TenantId
        +PlanTier PlanTier
        +SubscriptionStatus Status
        +Money MonthlyFee
        +BillingCycle BillingCycle
        +PaymentMethodSummary PaymentMethod
        +DateTimeOffset StartedAtUtc
        +ActivateStandardPlan(Guid tenantId, PaymentMethodSummary pm, DateTimeOffset nowUtc)$ Subscription
    }

    class BillingCycle {
        <<ValueObject>>
        +DateOnly PeriodStart
        +DateOnly PeriodEnd
        +CreateMonthly(DateOnly startDate)$ BillingCycle
    }

    class PaymentMethodSummary {
        <<ValueObject>>
        +string Brand
        +string Last4
        +string ExternalToken
        +Create(string brand, string last4, string token)$ PaymentMethodSummary
    }

    class SoftwareInvoice {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid SubscriptionId
        +string InvoiceNumber
        +InvoiceType InvoiceType
        +InvoiceStatus Status
        +Money TotalAmount
        +DateTimeOffset IssuedAtUtc
        +DateTimeOffset DueAtUtc
        +IReadOnlyCollection~InvoiceLineItem~ LineItems
        +IssueForSubscription(Guid tenantId, Subscription sub, DateTimeOffset nowUtc)$ SoftwareInvoice
    }

    class InvoiceLineItem {
        <<Entity>>
        +Guid TenantId
        +Guid InvoiceId
        +LineItemCategory Category
        +string Description
        +int Quantity
        +Money UnitAmount
        +Money LineTotal
    }

    class AuditEntry {
        <<AggregateRoot>>
        +Guid TenantId
        +ActorContext Actor
        +string Action
        +string EntityType
        +string EntityId
        +string BeforeJson
        +string AfterJson
        +string CorrelationId
        +DateTimeOffset OccurredAtUtc
        +Record(...)$ AuditEntry
    }

    class ExceptionTicket {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid RenewalOrderId
        +Guid PtoTransactionId
        +string Channel
        +ExceptionCategory Category
        +ExceptionPriority Priority
        +DateOnly DueDate
        +ExceptionStatus Status
        +string Summary
        +string Detail
        +string ResolutionAction
        +Open(...)$ ExceptionTicket
        +Resolve(string action, string notes, string actorId, DateTimeOffset nowUtc)
    }

    AggregateRoot~TId~ <|-- Tenant
    AggregateRoot~TId~ <|-- Subscription
    AggregateRoot~TId~ <|-- SoftwareInvoice
    AggregateRoot~TId~ <|-- AuditEntry
    AggregateRoot~TId~ <|-- ExceptionTicket
    Subscription *-- Money
    Subscription *-- BillingCycle
    Subscription *-- PaymentMethodSummary
    SoftwareInvoice *-- Money
    SoftwareInvoice "1" *-- "1..*" InvoiceLineItem
```

#### B. `Docketing` (`BR-02`, `BR-09`) & `Payments` (`BR-03`–`BR-06`, `BR-08`) Domain Class Diagram

```mermaid
classDiagram
    class IpAsset {
        <<AggregateRoot>>
        +Guid TenantId
        +IpAssetType AssetType
        +JurisdictionCode Jurisdiction
        +string Title
        +string OfficialNumber
        +DateOnly FilingDate
        +DateOnly GrantDate
        +IpAssetStatus Status
        +Create(Guid tenantId, IpAssetType type, JurisdictionCode jur, string title, string num, DateOnly grantDate, DateOnly filingDate, DateTimeOffset nowUtc)$ IpAsset
    }

    class DocketEvent {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid AssetId
        +DocketEventType EventType
        +string WindowLabel
        +DeadlineWindow Window
        +RuleVersion RuleVersion
        +DocketVerificationStatus VerificationStatus
        +string VerifiedByActorId
        +DateTimeOffset VerifiedAtUtc
        +CreateCalculated(...)$ DocketEvent
        +Verify(string actorId, string actorRole, DateTimeOffset nowUtc)
    }

    class DocumentAttachment {
        <<AggregateRoot>>
        +long MaxFileSizeBytes = 20971520$
        +Guid TenantId
        +DocumentOwnerType OwnerType
        +Guid OwnerId
        +string FileName
        +string ContentType
        +long FileSizeBytes
        +string BlobUri
        +string Sha256Hash
        +CreatePdf(...)$ DocumentAttachment
    }

    class DeterministicDeadlineCalculator {
        <<DomainService>>
        +CalculateInitialEvents(IpAsset asset, DateTimeOffset nowUtc)$ IReadOnlyList~DocketEvent~
        +CalculateNextWindow(IpAsset asset, string completedWindowLabel, DateOnly completedDueDate, DateTimeOffset nowUtc)$ DocketEvent
        +RollOverWeekend(DateOnly rawDate)$ DateOnly
    }

    class RenewalOrder {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid DocketEventId
        +Guid AssetId
        +string AssetType
        +string JurisdictionCode
        +string WindowLabel
        +DateOnly DueDate
        +DateOnly GraceEndDate
        +PtoChannel Channel
        +Money QuotedPtoFee
        +Money QuotedAgentFee
        +Money QuotedServiceFee
        +RenewalOrderStatus Status
        +int AttemptCount
        +Guid ConfirmedReceiptDocumentId
        +CreateEstimated(...)$ RenewalOrder
        +Instruct(RenewalDecision decision, string actorId, string actorRole, DateTimeOffset nowUtc)
        +Approve(string actorId, string actorRole, DateTimeOffset nowUtc)
        +MarkDispatched(DateTimeOffset nowUtc) IdempotencyKey
        +MarkAwaitingConfirmation(string note, DateTimeOffset nowUtc)
        +MarkException(string reason, DateTimeOffset nowUtc)
        +ConfirmPaid(Guid receiptDocId, string externalRef, Money actualPto, Money actualAgent, DateTimeOffset nowUtc)
        +PrepareControlledRetry(string opsActorId, string opsRole, DateTimeOffset nowUtc)
    }

    class PtoTransaction {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid RenewalOrderId
        +PtoChannel Channel
        +IdempotencyKey IdempotencyKey
        +int AttemptNumber
        +string BatchId
        +PtoTransactionStatus Status
        +string ExternalReference
        +Guid ReceiptDocumentId
        +long ActualPtoFeeMinorUnits
        +long ActualAgentFeeMinorUnits
        +CreateSubmitted(...)$ PtoTransaction
        +MarkAwaitingConfirmation(string externalRef, string batchId)
        +MarkTimedOut(string detail)
        +MarkFailed(string failureCode, string failureDetail, string batchId)
        +MarkFeeVariance(string externalRef, Money actualPto, Money actualAgent, string detail)
        +MarkConfirmed(string externalRef, Guid receiptDocId, Money actualPto, Money actualAgent, DateTimeOffset nowUtc)
    }

    class RenewalInvoice {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid RenewalOrderId
        +string InvoiceNumber
        +string InvoiceType
        +RenewalInvoiceStatus Status
        +Money TotalAmount
        +IReadOnlyCollection~RenewalInvoiceLineItem~ LineItems
        +IssueForConfirmedOrder(RenewalOrder order, DateTimeOffset nowUtc)$ RenewalInvoice
    }

    class IdempotencyKey {
        <<ValueObject>>
        +string Value
        +Create(Guid renewalOrderId, int attemptNumber)$ IdempotencyKey
        +FromExisting(string value)$ IdempotencyKey
    }

    class FeeScheduleCalculator {
        <<DomainService>>
        +long FeeVarianceToleranceMinorUnits = 2500$
        +ResolveChannel(string jurisdictionCode)$ PtoChannel
        +CalculateQuote(string assetType, string jurisdictionCode, string windowLabel)$ FeeBreakdown
    }

    IpAsset "1" <-- "1..*" DocketEvent : AssetId
    DeterministicDeadlineCalculator ..> IpAsset : reads
    DeterministicDeadlineCalculator ..> DocketEvent : creates
    RenewalOrder "1" <-- "1..*" PtoTransaction : RenewalOrderId
    RenewalOrder "1" <-- "0..1" RenewalInvoice : RenewalOrderId
    PtoTransaction *-- IdempotencyKey
    FeeScheduleCalculator ..> RenewalOrder : quotes
```

---

### 1.3 Module-by-Module Catalog: Commands, Queries, Ports & Adapters (`[IMPLEMENTED]`)

#### 1.3.1 `Tenancy` Bounded Context (`backend/src/Modules/Tenancy/`)

- **Domain (`IpPlatform.Modules.Tenancy.Domain`):**
  - Aggregates & Entities: `Tenant` (`Aggregates/Tenant.cs`), `Subscription` (`Aggregates/Subscription.cs`, `StandardPlanMonthlyMinorUnits = 50_000L` = \$500.00 USD), `SoftwareInvoice` (`Aggregates/SoftwareInvoice.cs`), `InvoiceLineItem` (`Entities/InvoiceLineItem.cs`).
  - Value Objects & Enums: `BillingCycle` (`ValueObjects/BillingCycle.cs`), `PaymentMethodSummary` (`ValueObjects/PaymentMethodSummary.cs` — `Brand`, `Last4`, `ExternalToken`), `TenantStatus` (`ACTIVE`, `SUSPENDED`), `PlanTier` (`STANDARD`), `SubscriptionStatus` (`ACTIVE`, `CANCELED`), `InvoiceType` (`SOFTWARE`, `RENEWAL`), `InvoiceStatus` (`ISSUED`, `PAID`, `VOID`), `LineItemCategory` (`SUBSCRIPTION`, `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`).
- **Application (`IpPlatform.Modules.Tenancy.Application`):**
  - Commands/Queries: `OnboardTenantCommand` + `OnboardTenantCommandValidator` + `OnboardTenantCommandHandler` (enforces `Roles.System`, normalizes legal-name uniqueness check, creates `Tenant`, `Subscription`, `SoftwareInvoice`, and enqueues `TenantOnboardedIntegrationEvent` into `tenancy.outbox_messages`), `GetInvoicesQuery` + `GetInvoicesQueryHandler` (restricted to `COMPANY_ADMIN` and `FINANCE_APPROVER`).
  - Ports (`Ports/TenancyPorts.cs`): `ITenantRepository`, `ISubscriptionRepository`, `ISoftwareInvoiceRepository`, `ITenancyUnitOfWork : IUnitOfWork, IOutboxWriter`.
- **Infrastructure (`IpPlatform.Modules.Tenancy.Infrastructure`):**
  - `TenancyDbContext`, `TenancyUnitOfWork`, `TenantRepository`, `SubscriptionRepository`, `SoftwareInvoiceRepository`, migration `20261225172119_InitialTenancy` (includes case-insensitive functional index `CREATE UNIQUE INDEX ux_tenants_legal_name_lower ON tenancy.tenants (LOWER(legal_name))`).

#### 1.3.2 `Docketing` Bounded Context (`backend/src/Modules/Docketing/`)

- **Domain (`IpPlatform.Modules.Docketing.Domain`):**
  - Aggregates: `IpAsset` (`PATENT`, `TRADEMARK`), `DocketEvent` (`UNVERIFIED` -> `VERIFIED`), `DocumentAttachment` (`ASSET` / `PTO_TRANSACTION`, enforces `application/pdf`, `%PDF-` magic-header validation in handler, `<= 20 MB`, `char(64)` lowercase SHA-256 hex digest, filename sanitization).
  - Value Objects & Services: `JurisdictionCode` (`US`, `EP`, `JP`, `GB`, `DE`, `CA`, `AU`), `DeadlineWindow` (`WindowOpenDate`, `RawDueDate`, `DueDate`, `GraceEndDate`), `RuleVersion`, `DeterministicDeadlineCalculator`:
    - **U.S. Patent (`US-PAT-MAINT-2026.1`):** 3.5-year (`US_MAINT_3_5Y`, `grant_date + 3y + 6m`), 7.5-year (`US_MAINT_7_5Y`, `grant_date + 7y + 6m`), and 11.5-year (`US_MAINT_11_5Y`, `grant_date + 11y + 6m`) windows; opens 6 months prior, 6-month grace period, Saturday/Sunday `DueDate` rolled forward to Monday (`RollOverWeekend`).
    - **Non-U.S. Patent (`EP`/`JP`/etc., `{JUR}-PAT-ANNUITY-2026.1`):** Annual renewal (`ANNUITY_YEAR_{N}`, `N >= 3`, max 20 years) computed relative to `filing_date ?? grant_date` with automatic next-year rollover on payment confirmation.
    - **Trademark (`{JUR}-TM-RENEWAL-2026.1`):** 10-year renewal cycles (`TM_RENEWAL_{N*10}Y`) from `grant_date` (opens 12 months prior, 6-month grace).
- **Application (`IpPlatform.Modules.Docketing.Application`):**
  - Commands/Queries: `CreateAssetCommand`, `VerifyDocketEventCommand` (`IP_MANAGER` only; enqueues `DocketEventVerifiedIntegrationEvent`), `UploadDocumentCommand` (streams bytes, checks `%PDF-` signature, computes SHA-256 via `SHA256.HashData`, uploads to `IFileStorageService`, persists `DocumentAttachment`), `RollOverDocketCommand` (idempotently creates next `UNVERIFIED` window when a renewal is confirmed), `DownloadDocumentQuery` (returns `404` on cross-tenant access), `ListAssetsQuery`.
  - Ports (`Ports/DocketingPorts.cs`): `IIpAssetRepository`, `IDocketEventRepository`, `IDocumentAttachmentRepository`, `IDocketingUnitOfWork : IUnitOfWork, IOutboxWriter`.
- **Infrastructure (`IpPlatform.Modules.Docketing.Infrastructure`):**
  - `DocketingDbContext`, `DocketingUnitOfWork`, `AzureBlobStorageService` (`Storage/AzureBlobStorageService.cs` — uses `ConnectionString` locally against Azurite container `ip-documents`, or `ServiceUri` / `AccountName` + `DefaultAzureCredential` Workload Identity on AKS; blob path `{tenantId:D}/{ownerType}/{ownerId:D}/{documentId:D}_{fileName}`), `DocumentAttachmentRecorder` (implements `IDocumentAttachmentRecorder`), `RenewalConfirmedConsumer` (consumes `RenewalConfirmedIntegrationEvent` to invoke `RollOverDocketCommand`).

#### 1.3.3 `Payments` Bounded Context (`backend/src/Modules/Payments/`)

- **Domain (`IpPlatform.Modules.Payments.Domain`):**
  - Aggregates & Entities: `RenewalOrder` (`Aggregates/RenewalOrder.cs`), `PtoTransaction` (`Aggregates/PtoTransaction.cs`), `RenewalInvoice` (`Aggregates/RenewalInvoice.cs`), `RenewalInvoiceLineItem` (`Entities/RenewalInvoiceLineItem.cs`).
  - Value Objects & Services: `FeeBreakdown` (`PtoFee`, `AgentFee`, `ServiceFee`, `Total`), `IdempotencyKey` (`{renewalOrderId:N}:{attemptNumber}`), `FeeScheduleCalculator` (`Services/FeeScheduleCalculator.cs`):
    - Channel Routing: `US` -> `PtoChannel.API_REST`; `EP`, `DE`, `GB` -> `PtoChannel.BULK_CSV`; `JP` and all other jurisdictions -> `PtoChannel.LOCAL_AGENT`.
    - Deterministic Fee Table (USD minor units): `US` Patent (`3.5Y`: `160_000` PTO / `0` Agent / `15_000` Service; `7.5Y`: `360_000` / `0` / `15_000`; `11.5Y`: `770_000` / `0` / `15_000`), `EP`/`DE`/`GB` Patent (`145_000` PTO / `0` Agent / `17_500` Service), `JP`/Foreign Agent Patent (`180_000` PTO / `45_000` Agent / `20_000` Service), Trademark (`95_000` PTO / `0` or `35_000` Agent / `15_000` Service).
    - Fee Variance Tolerance: `FeeVarianceToleranceMinorUnits = 2_500L` (\$25.00).
- **Application (`IpPlatform.Modules.Payments.Application`):**
  - Commands/Queries: `CreateRenewalOrderFromDocketCommand`, `InstructRenewalCommand` (`IP_MANAGER`), `ApproveRenewalCommand` (`FINANCE_APPROVER`; enqueues `RenewalApprovedIntegrationEvent`), `DispatchRenewalCommand` (invoked by `RenewalApprovedConsumer` for `API_REST` and `LOCAL_AGENT`; holds `BULK_CSV` orders for batching), `DispatchBulkBatchCommand` (bundles `APPROVED` `BULK_CSV` orders via `IBulkPtoBatchGateway.SubmitBatchAsync`), `CheckPtoStatusCommand` (read-only status poll after `TIMEOUT`), `ReconcileReceiptCommand` (verifies fee variance `<= 2_500L` unless `AllowFeeVarianceOverride = true`, stores Receipt PDF via `IDocumentAttachmentRecorder`, marks `CONFIRMED_PAID`, issues `RenewalInvoice`, enqueues `RenewalConfirmedIntegrationEvent`), `ResolveExceptionCommand` (`PLATFORM_OPS`: `CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, `MANUAL_RECEIPT`), `ListRenewalsQuery`, `ListRenewalInvoicesQuery`.
  - Ports: `IPtoPaymentGateway`, `IBulkPtoBatchGateway`, `IPtoGatewayResolver`, `IMockPtoModeStore`, `IRenewalOrderRepository`, `IPtoTransactionRepository`, `IRenewalInvoiceRepository`, `IPaymentsUnitOfWork`.
- **Infrastructure (`IpPlatform.Modules.Payments.Infrastructure`):**
  - 3 Mock PTO Adapters (`PtoAdapters/`):
    1. `MockApiPtoAdapter` (`API_REST`): supports `SUCCESS` (generates deterministic `%PDF-1.4` receipt via `MockReceiptPdfGenerator`), `TIMEOUT` (throws `TimeoutException` after storing in-flight transaction for later `CheckStatusAsync` inquiry), and `HTTP_500` (`Rejected`).
    2. `MockBulkPtoAdapter` (`BULK_CSV`): serializes batch CSV (`idempotency_key,renewal_order_id,tenant_id,asset_id,jurisdiction,window_label,pto_fee_minor_units,currency`) and uploads to `atmoz/sftp` (`localhost:2222`, `/upload/pto_batch_{batchId}.csv`) via `SSH.NET 2026.0.1`; supports `SUCCESS`, `INSUFFICIENT_FUNDS` (entire batch rejected), and `PARTIAL_FAIL` (even-indexed lines succeed, odd-indexed lines fail into isolated `ExceptionTicket`s).
    3. `MockAgentPtoAdapter` (`LOCAL_AGENT`): supports `SUCCESS` (`AwaitingConfirmation` pending manual agent receipt PDF upload in `/ops`) and `FEE_VARIANCE` (reports `+12_000` minor units = +\$120.00 surcharge exceeding the \$25.00 tolerance).
  - MassTransit Consumers (`Messaging/PaymentsConsumers.cs`): `DocketEventVerifiedConsumer`, `RenewalApprovedConsumer` (bound to explicit queue `renewals-dispatch` matching KEDA `ScaledObject`), `CheckPtoStatusConsumer`, `CheckPaymentRailStatusConsumer`.
  - **Slice 5 Card & Corporate ACH REST API Rails (`[IMPLEMENTED]`):**
    - Domain: `TenantPaymentInstrument` (PCI-DSS SAQ-A tokenized `pm_cc_*` / `ba_tok_*` vault tokens, `PciSafetyGuard` raw-PAN guard, `AbaRoutingSummary` mod-10 checksum, 3-strike micro-deposit lockout), `PaymentInstruction` + `PaymentRailAttempt` (Card Auth -> Capture -> Dispute; ACH `CCD`/`CTX` -> `ACCEPTED_BY_ODFI` -> `SETTLED_PROVISIONAL` / `RETURNED` with `R01` max-2-retry cap & `R29` zero-retry debit-filter block), `AchSecCode`, `AchReturnReason`.
    - Application: `RegisterPaymentInstrumentCommand`, `VerifyMicroDepositsCommand`, `AuthorizeCardPaymentCommand`, `CaptureCardPaymentCommand`, `InitiateAchTransferCommand`, `ProcessPaymentWebhookCommand`, `InquirePaymentRailStatusCommand`, `ListPaymentInstrumentsQuery`, `ListPaymentInstructionsQuery`; Ports `IPaymentRailAdapter`, `IPaymentRailResolver`, `IMockRailModeStore`, `IWebhookSignatureVerifier`, `ITenantPaymentInstrumentRepository`, `IPaymentInstructionRepository`, `IInboundWebhookInboxStore`.
    - Infrastructure & API: `MockCardPaymentRailAdapter`, `MockAchApiRailAdapter`, `HmacSha256WebhookVerifier` (`CryptographicOperations.FixedTimeEquals` + 300s replay window), `PaymentRailEndpoints` (`/api/v1/payment-instruments`, `/api/v1/payments/instructions`, `/api/v1/webhooks/payments/{provider}`, `/api/v1/mocks/rails/*`), `InvoiceFundedConsumer` in `Tenancy.Infrastructure`, and `AddCardAndAchApiRails` migration.
  - **Slice 6 NACHA (`CCD`/`CTX`) & Virtual Card PGP SFTP Batches (`[IMPLEMENTED]`):**
    - Domain: `DisbursementBatch` + `DisbursementBatchItem`, `NachaTraceNumber`, `NachaEntryHash` (rightmost 10 digits wrapping), `FileIdModifier` (`A`–`Z`, `0`–`9`), 45-minute ack timeout detection (`IsAckOverdue`).
    - Application: `GenerateAndUploadNachaBatchCommand`, `GenerateAndUploadVirtualCardBatchCommand`, `IngestBankFunctionalAckCommand`, `IngestNachaReturnFileCommand`, `IngestVirtualCardSettlementFileCommand`, `ListDisbursementBatchesQuery`; Ports `IBatchFileGenerator<T>`, `IPgpCryptoService`, `IBankSftpTransport`, `IDisbursementBatchRepository`.
    - Infrastructure & API: `NachaFileGenerator` (strict 94-byte ASCII + block-10 `9999...` padding + `CTX` multi-addenda), `VirtualCardBatchFileGenerator` (`H`/`D`/`T`), `PgpCryptoService` (`BouncyCastle.Cryptography` AES-256 + SHA-256 signing/verification), `SshNetBankSftpTransport` (atomic `.part` rename + `.sha256` sidecars), `DisbursementBatchEndpoints`, and `AddNachaAndVirtualCardBatches` migration.
  - **Slice 7 Positive Pay Controls (`[IMPLEMENTED]`):**
    - Domain: `PositivePayIssueRecord`, `PositivePayException` (enforcing `FINANCE_APPROVER` + separation-of-duties on `PAY` overrides and T-15m fail-closed `AUTO_RETURNED_AT_CUTOFF`), `BankCutoffWindow`.
    - Application & Infrastructure: `TransmitPositivePayIssueBatchCommand`, `IngestPositivePayExceptionsCommand`, `DecidePositivePayExceptionCommand`, `EnforcePositivePayCutoffDefaultsCommand`, `ListPositivePayExceptionsQuery`, `PositivePayIssueFileGenerator`, `PositivePayDecisionFileGenerator`, `PositivePayEndpoints`, `TimeProvider` injection, and `AddPositivePayControls` migration.
  - **Slice 8 ANSI X9 BAI2 Parser, 3-Way Cash Reconciliation & Suspense Ledger (`[IMPLEMENTED]`):**
    - Domain: `Bai2StatementFile`, `Bai2TransactionLine`, `CashReconciliationMatch`, `VarianceJournalLine`, `SuspenseLedgerEntry`, `ThreeWayCashReconciliationEngine` (4-pass exact / batch / `<= 2_500L` tolerance / Suspense routing), and `RenewalOrder.CashReconciliationStatus` (`RECEIPT_VERIFIED_AWAITING_BAI2` -> `CASH_RECONCILED` requiring Leg 3 Receipt PDF).
    - Application & Infrastructure: `IngestBai2StatementCommand`, `ResolveSuspenseEntryCommand`, `GetCashReconciliationSummaryQuery`, `ListSuspenseEntriesQuery`, `AnsiBai2StatementParser` (fail-closed `01`..`99` + `88` continuation validation), `Bai2ReconciliationEndpoints`, and `AddBai2AndThreeWayReconciliation` migration.

#### 1.3.4 `OpsAudit` Bounded Context (`backend/src/Modules/OpsAudit/`)

- **Domain (`IpPlatform.Modules.OpsAudit.Domain`):**
  - Aggregates: `AuditEntry` (insert-only, zero mutator methods), `ExceptionTicket` (`OPEN` -> `RESOLVED`).
  - Value Objects & Enums: `ActorContext`, `SlaPriorityCalculator` (`<= 7` days to `DueDate` -> `CRITICAL`; `<= 30` days -> `HIGH`; `<= 60` days -> `MEDIUM`; `> 60` days -> `LOW`), `ExceptionCategory` (`PTO_TIMEOUT`, `HTTP_ERROR`, `INSUFFICIENT_FUNDS`, `PARTIAL_BATCH_FAILURE`, `FEE_VARIANCE`, `AGENT_PENDING_RECEIPT`).
- **Application & Infrastructure:**
  - `ListExceptionsQuery`, `OpsAuditDbContext`, `SqlAuditEntryWriter` (raw parameterized `NpgsqlCommand` `INSERT INTO ops.audit_entries` reusing active `DbConnection` + `DbTransaction`), `ExceptionTicketService`, migrations `20261225172118_InitialOpsAudit` (with PL/pgSQL trigger `trg_audit_entries_immutable`) and `20261225193308_AddExceptionTickets`.

---

### 1.4 PostgreSQL 16 Physical Schema, Constraints & Fail-Closed Query Filters (`[IMPLEMENTED]`)

All 29 tables live in a single PostgreSQL 16 database (`ip_platform`) partitioned across 4 schema namespaces (`tenancy`, `docketing`, `payments`, `ops`). Foreign keys never cross schema boundaries.

| Schema.Table | Primary Key | Unique & Performance Indexes | Check Constraints / Triggers | Global EF Core Query Filter |
| :--- | :--- | :--- | :--- | :--- |
| `tenancy.tenants` | `id` (`uuid`) | `ux_tenants_legal_name_lower` (`LOWER(legal_name)`), `ix_tenants_legal_name` | — | Self-scoped by `Id` lookup |
| `tenancy.subscriptions` | `id` (`uuid`) | `ux_subscriptions_tenant_active` (`tenant_id WHERE status = 'ACTIVE'`), `ix_subscriptions_tenant_id` | `ck_subscriptions_monthly_amount_positive`, `ck_subscriptions_period_valid` | `TenantId == ctx.TenantId` |
| `tenancy.software_invoices` | `id` (`uuid`) | `ux_software_invoices_number` (`invoice_number`), `ix_software_invoices_tenant_id` | `ck_software_invoices_total_non_negative` | `TenantId == ctx.TenantId` |
| `tenancy.invoice_line_items` | `id` (`uuid`) | `ix_invoice_line_items_tenant_id`, `ix_invoice_line_items_invoice_id` | `ck_invoice_line_items_quantity_positive`, `ck_invoice_line_items_unit_non_negative`, `ck_invoice_line_items_total_non_negative` | `TenantId == ctx.TenantId` |
| `tenancy.outbox_messages` | `id` (`uuid`) | `ix_outbox_messages_unprocessed` (`WHERE processed_at_utc IS NULL`), `ix_outbox_messages_tenant_id` | — | `TenantId == ctx.TenantId` |
| `docketing.ip_assets` | `id` (`uuid`) | `ux_ip_assets_tenant_jurisdiction_number` (`tenant_id, jurisdiction_code, official_number`), `ix_ip_assets_tenant_id` | `ck_ip_assets_filing_lte_grant` | `TenantId == ctx.TenantId` |
| `docketing.docket_events` | `id` (`uuid`) | `ux_docket_events_tenant_asset_window` (`tenant_id, asset_id, window_label`), `ix_docket_events_tenant_id`, `ix_docket_events_asset_id` | `ck_docket_events_window_order` (`window_open_date <= due_date <= grace_end_date`) | `TenantId == ctx.TenantId` |
| `docketing.document_attachments` | `id` (`uuid`) | `ix_document_attachments_owner` (`tenant_id, owner_type, owner_id`), `ix_document_attachments_tenant_id` | `ck_document_attachments_size_positive`, `ck_document_attachments_pdf` (`content_type = 'application/pdf'`) | `TenantId == ctx.TenantId` |
| `docketing.outbox_messages` | `id` (`uuid`) | `ix_outbox_messages_unprocessed`, `ix_outbox_messages_tenant_id` | — | `TenantId == ctx.TenantId` (`IgnoreQueryFilters()` in `OutboxRelayWorker`) |
| `payments.renewal_orders` | `id` (`uuid`) | `ux_renewal_orders_tenant_docket_event` (`tenant_id, docket_event_id`), `ix_renewal_orders_tenant_id` | `ck_renewal_orders_fees_non_negative`, `ck_renewal_orders_attempt_non_negative` | `TenantId == ctx.TenantId` |
| `payments.pto_transactions` | `id` (`uuid`) | `ux_pto_transactions_idempotency_key` (`tenant_id, idempotency_key`), `ix_pto_transactions_order_id`, `ix_pto_transactions_tenant_id` | `ck_pto_transactions_attempt_positive` (`attempt_number > 0`) | `TenantId == ctx.TenantId` |
| `payments.renewal_invoices` | `id` (`uuid`) | `ux_renewal_invoices_number` (`invoice_number`), `ux_renewal_invoices_order` (`tenant_id, renewal_order_id`), `ix_renewal_invoices_tenant_id` | `ck_renewal_invoices_total_non_negative` | `TenantId == ctx.TenantId` |
| `payments.renewal_invoice_line_items` | `id` (`uuid`) | `ix_renewal_invoice_line_items_invoice_id`, `ix_renewal_invoice_line_items_tenant_id` | `ck_renewal_invoice_line_items_quantity_positive`, `ck_renewal_invoice_line_items_non_negative` | `TenantId == ctx.TenantId` |
| `payments.tenant_payment_instruments` | `id` (`uuid`) | `ux_payment_instruments_tenant_token` (`tenant_id, external_token`), `ix_payment_instruments_tenant_id` | `ck_instruments_no_pan_length` (`char_length(last4) = 4`), `ck_instruments_failed_attempts_non_negative` | `TenantId == ctx.TenantId` |
| `payments.payment_instructions` | `id` (`uuid`) | `ix_payment_instructions_tenant_id`, `ix_payment_instructions_ext_tx` | `ck_payment_instructions_amount_positive`, `ck_payment_instructions_attempt_non_negative` | `TenantId == ctx.TenantId` |
| `payments.payment_rail_attempts` | `id` (`uuid`) | `ux_rail_attempts_tenant_idempotency` (`tenant_id, idempotency_key`), `ix_rail_attempts_instruction_id`, `ix_rail_attempts_tenant_id` | `ck_rail_attempts_attempt_positive` | `TenantId == ctx.TenantId` |
| `payments.inbound_webhook_events` | `id` (`uuid`) | `ux_inbound_webhooks_provider_event` (`provider, provider_event_id`) | — | Public signed-webhook deduplication inbox |
| `payments.disbursement_batches` | `id` (`uuid`) | `ux_disbursement_batches_number`, `ux_disbursement_batches_date_modifier` (`tenant_id, rail, file_date, file_id_modifier`), `ix_disbursement_batches_tenant_id` | `ck_disbursement_batches_record_count_positive`, `ck_disbursement_batches_totals_non_negative` | `TenantId == ctx.TenantId` |
| `payments.disbursement_batch_items` | `id` (`uuid`) | `ix_disbursement_batch_items_batch_id`, `ix_disbursement_batch_items_trace`, `ix_disbursement_batch_items_tenant_id` | `ck_disbursement_batch_items_seq_positive`, `ck_disbursement_batch_items_amount_positive` | `TenantId == ctx.TenantId` |
| `payments.positive_pay_issues` | `id` (`uuid`) | `ux_positive_pay_issues_serial` (`tenant_id, instrument_kind, serial_or_company_id`), `ix_positive_pay_issues_tenant_id` | `ck_positive_pay_issues_amount_positive` | `TenantId == ctx.TenantId` |
| `payments.positive_pay_exceptions` | `id` (`uuid`) | `ux_positive_pay_exceptions_bank_ref` (`tenant_id, bank_item_reference`), `ix_positive_pay_exceptions_tenant_id` | `ck_positive_pay_exceptions_amount_positive` | `TenantId == ctx.TenantId` |
| `payments.bai2_statement_files` | `id` (`uuid`) | `ux_bai2_files_sha256`, `ux_bai2_files_sender_file_id`, `ix_bai2_files_tenant_id` | `ck_bai2_files_record_count_positive` | `TenantId == ctx.TenantId` |
| `payments.bai2_transaction_lines` | `id` (`uuid`) | `ux_bai2_lines_file_bank_ref`, `ix_bai2_lines_tenant_id` | `ck_bai2_lines_amount_non_negative` | `TenantId == ctx.TenantId` |
| `payments.cash_reconciliation_matches` | `id` (`uuid`) | `ix_cash_recon_matches_tenant_id`, `ix_cash_recon_matches_bai2_line` | — | `TenantId == ctx.TenantId` |
| `payments.variance_journal_lines` | `id` (`uuid`) | `ix_variance_journal_tenant_id` | — | `TenantId == ctx.TenantId` |
| `payments.suspense_ledger_entries` | `id` (`uuid`) | `ix_suspense_entries_tenant_status`, `ix_suspense_entries_tenant_id` | `ck_suspense_amount_non_negative` | `TenantId == ctx.TenantId` |
| `payments.outbox_messages` | `id` (`uuid`) | `ix_payments_outbox_unprocessed`, `ix_payments_outbox_tenant_id` | — | `TenantId == ctx.TenantId` (`IgnoreQueryFilters()` in `OutboxRelayWorker`) |
| `ops.audit_entries` | `id` (`uuid`) | `ix_audit_entries_tenant_occurred` (`tenant_id ASC, occurred_at_utc DESC`), `ix_audit_entries_tenant_id` | Trigger `trg_audit_entries_immutable` -> `ops.prevent_audit_mutation()` blocks `UPDATE`/`DELETE` | Explicit `Where(x => x.TenantId == tenantId)` in `AuditEntryRepository` |
| `ops.exception_tickets` | `id` (`uuid`) | `ix_exception_tickets_tenant_status_due` (`tenant_id, status, due_date`), `ix_exception_tickets_tenant_id` | — | Explicit `Where(x => x.TenantId == tenantId)` in `ExceptionTicketRepository` & `ExceptionTicketService` |

> [!IMPORTANT]
> **Minor As-Built Observations in `Host.Api` (`[IMPLEMENTED]` vs. Target Hardening):**
> 1. `OutboxRelayWorker` (`backend/src/Host.Api/Workers/OutboxRelayWorker.cs`) currently polls `DocketingDbContext.OutboxMessages` and `PaymentsDbContext.OutboxMessages` every `250 ms` (batch size `25`, max retries `10`). `TenancyDbContext.OutboxMessages` persists `TenantOnboardedIntegrationEvent` atomically during `POST /api/v1/tenants` but has no downstream consumer yet and is not currently polled by `OutboxRelayWorker`.
> 2. `Program.cs` currently configures `x.UsingRabbitMq(...)` unconditionally, whereas `infra/helm/ip-platform/values.yaml` configures `messaging.transport: AzureServiceBus`. Adding the `if (transport == "AzureServiceBus") x.UsingAzureServiceBus(...)` conditional branch in `Program.cs` is tracked in [SPEC-payment-rails-and-reconciliation.md](SPEC-payment-rails-and-reconciliation.md) (Section 3 Gap Matrix) and [Slice 4](../plans/slice-04-e2e-cicd-and-aks.md).

---

### 1.5 Critical Sequence Diagrams (`BR-01` Through `BR-09`) (`[IMPLEMENTED]`)

#### Flow A (`BR-01`, `BR-08`): Tenant Onboarding, `$500/mo` Subscription & `SOFTWARE` Invoice

```mermaid
sequenceDiagram
    autonumber
    actor Admin as Onboarding UI (/onboarding)
    participant API as TenancyEndpoints (POST /api/v1/tenants)
    participant H as OnboardTenantCommandHandler
    participant Dom as Tenant + Subscription + SoftwareInvoice
    participant UoW as TenancyUnitOfWork (TenancyDbContext)
    participant Aud as AuditSaveChangesInterceptor -> ops.audit_entries

    Admin->>API: POST /api/v1/tenants (X-Role: SYSTEM, LegalName, PaymentMethodToken)
    API->>H: Send(OnboardTenantCommand)
    H->>UoW: ExistsByNormalizedLegalNameAsync(legalName)
    alt Duplicate Legal Name
        H-->>API: throw DomainException("DUPLICATE_TENANT_NAME", 409)
    end
    H->>Dom: Tenant.Onboard(...)
    H->>Dom: Subscription.ActivateStandardPlan(tenantId, PaymentMethodSummary, 50_000 USD)
    H->>Dom: SoftwareInvoice.IssueForSubscription(SUBSCRIPTION line = 50_000 USD)
    H->>UoW: Enqueue(TenantOnboardedIntegrationEvent) -> tenancy.outbox_messages
    H->>UoW: SaveChangesAsync() (BEGIN TX)
    UoW->>Aud: SavedChangesAsync() -> INSERT ops.audit_entries (TENANT_ONBOARDED, SUBSCRIPTION_ACTIVATED, SOFTWARE_INVOICE_ISSUED)
    UoW-->>H: COMMIT TX
    H-->>API: OnboardTenantResultDto (201 Created)
```

#### Flow B (`BR-02`, `BR-09`): Asset Creation, Grant PDF Upload, Deadline Verification & Outbox Quote Generation

```mermaid
sequenceDiagram
    autonumber
    actor IPM as IP Manager (/portfolio)
    participant API as DocketingEndpoints
    participant Blob as AzureBlobStorageService (Azurite / Blob)
    participant DockUoW as DocketingUnitOfWork (docketing + ops)
    participant Relay as OutboxRelayWorker (250ms poll)
    participant Bus as MassTransit (RabbitMQ)
    participant PayH as DocketEventVerifiedConsumer -> CreateRenewalOrderFromDocketCommand

    IPM->>API: POST /api/v1/assets (US Patent, GrantDate)
    API->>DockUoW: IpAsset.Create + DeterministicDeadlineCalculator.CalculateInitialEvents (3.5Y, 7.5Y, 11.5Y UNVERIFIED)
    DockUoW-->>IPM: 201 Created (Asset + 3 UNVERIFIED DocketEvents + ops.audit_entries)

    IPM->>API: POST /api/v1/documents (ownerType=ASSET, %PDF- multipart)
    API->>API: Validate %PDF- header, <=20MB, compute SHA-256 hex
    API->>Blob: UploadAsync("{tenantId}/ASSET/{assetId}/{docId}_{sanitized}.pdf")
    API->>DockUoW: Save DocumentAttachment + ops.audit_entries (DOCUMENT_ATTACHED)
    DockUoW-->>IPM: 201 Created (X-Document-Sha256 ready for download)

    IPM->>API: POST /api/v1/docket-events/{id}/verify (X-Role: IP_MANAGER)
    API->>DockUoW: DocketEvent.Verify() + Enqueue(DocketEventVerifiedIntegrationEvent) + SaveChangesAsync()
    Note over DockUoW: Atomic commit: docketing.docket_events (VERIFIED)<br/>+ docketing.outbox_messages + ops.audit_entries (DOCKET_EVENT_VERIFIED)
    DockUoW-->>IPM: 200 OK

    Relay->>DockUoW: Poll unprocessed docketing.outbox_messages
    Relay->>Bus: Publish(DocketEventVerifiedIntegrationEvent)
    Bus->>PayH: Consume -> FeeScheduleCalculator.CalculateQuote(US, 3.5Y -> 160000 PTO + 15000 Service)
    PayH->>PayH: Idempotency check GetByDocketEventIdAsync -> RenewalOrder.CreateEstimated(ESTIMATED)
```

#### Flow C (`BR-03`–`BR-06`, `BR-08`, `BR-09`): Dual Approval, PTO Dispatch, Receipt Reconciliation, Rollover & Itemized `RENEWAL` Invoice

```mermaid
sequenceDiagram
    autonumber
    actor IPM as IP Manager (/renewals)
    actor Fin as Finance Approver (/renewals)
    participant API as PaymentsEndpoints
    participant PayUoW as PaymentsUnitOfWork (payments + ops)
    participant Bus as MassTransit (queue: renewals-dispatch)
    participant Disp as RenewalApprovedConsumer -> DispatchRenewalCommandHandler
    participant PTO as IPtoPaymentGateway (MockApiPtoAdapter)
    participant Rec as ReconcileReceiptCommandHandler
    participant Blob as DocumentAttachmentRecorder (Blob + docketing)
    participant Roll as RenewalConfirmedConsumer -> RollOverDocketCommand

    IPM->>API: POST /api/v1/renewals/{id}/instruct { decision: "PAY" }
    API->>PayUoW: RenewalOrder.Instruct(PAY) -> Status = INSTRUCTED_PAY + Audit
    PayUoW-->>IPM: 200 OK

    Fin->>API: POST /api/v1/renewals/{id}/approve (X-Role: FINANCE_APPROVER)
    Note over API,PayUoW: Golden Rule #1: Rejects with 409 if Status != INSTRUCTED_PAY
    API->>PayUoW: RenewalOrder.Approve() -> Status = APPROVED + Enqueue(RenewalApprovedIntegrationEvent)
    PayUoW-->>Fin: 200 OK

    Bus->>Disp: Consume from queue "renewals-dispatch"
    Disp->>PayUoW: RenewalOrder.MarkDispatched() -> IdempotencyKey "{orderId:N}:1" + PtoTransaction(SUBMITTED)
    Note over Disp,PayUoW: Golden Rule #2: Committed as DISPATCHED before network call (never CONFIRMED_PAID on send)
    Disp->>PTO: SubmitPaymentAsync(PtoPaymentRequest with IdempotencyKey)
    PTO-->>Disp: PtoSubmissionResult(ConfirmedWithReceipt, PdfBytes, ActualPtoFee)
    Disp->>Rec: Send(ReconcileReceiptCommand)
    Rec->>Blob: RecordGeneratedPdfAsync(ownerType=PTO_TRANSACTION, ReceiptPdfBytes, SHA-256)
    Rec->>PayUoW: RenewalOrder.ConfirmPaid() + PtoTransaction.MarkConfirmed() + RenewalInvoice.IssueForConfirmedOrder()
    Note over Rec,PayUoW: Golden Rule #5: Separate line items:<br/>PASS_THROUGH_PTO_FEE, PASS_THROUGH_AGENT_FEE, PLATFORM_SERVICE_FEE
    Rec->>PayUoW: Enqueue(RenewalConfirmedIntegrationEvent) + SaveChangesAsync()

    Bus->>Roll: Consume RenewalConfirmedIntegrationEvent
    Roll->>Roll: DeterministicDeadlineCalculator.CalculateNextWindow() -> new UNVERIFIED DocketEvent
```

#### Flow D (`BR-05`, `BR-07`): Timeout Safety (Zero Double-Pay) & Controlled Ops Retry

```mermaid
sequenceDiagram
    autonumber
    participant Disp as DispatchRenewalCommandHandler
    participant PTO as MockApiPtoAdapter (Mode = TIMEOUT)
    participant PayUoW as PaymentsUnitOfWork
    participant ExSvc as ExceptionTicketService (ops.exception_tickets)
    participant Chk as CheckPtoStatusConsumer -> CheckPtoStatusCommandHandler
    actor Ops as Platform Ops (/ops)

    Disp->>PTO: SubmitPaymentAsync(IdempotencyKey = "{orderId:N}:1")
    PTO--xDisp: throws TimeoutException
    Note over Disp: Golden Rule #3: NEVER auto-retry a timeout!
    Disp->>PayUoW: PtoTransaction.MarkTimedOut() + RenewalOrder.MarkAwaitingConfirmation()
    Disp->>PayUoW: Enqueue(CheckPtoStatusIntegrationEvent) + SaveChangesAsync()
    Disp->>ExSvc: CreateAsync(Category = PTO_TIMEOUT, SlaPriorityCalculator -> CRITICAL/HIGH)

    Chk->>PTO: CheckStatusAsync("{orderId:N}:1") (Read-Only Inquiry)
    alt Counterparty Settled Behind Timeout
        PTO-->>Chk: IsConfirmed = true + ReceiptPdfBytes
        Chk->>PayUoW: ReconcileReceiptCommand -> CONFIRMED_PAID (Zero Double-Pay!)
    else Counterparty Never Received Payment
        Ops->>PayUoW: POST /api/v1/ops/exceptions/{ticketId}/resolve { action: "CONTROLLED_RETRY" }
        PayUoW->>PayUoW: RenewalOrder.PrepareControlledRetry() -> Status = APPROVED + Enqueue(Attempt 2)
        Note over PayUoW: Next dispatch mints fresh IdempotencyKey "{orderId:N}:2"
    end
```

---

---

## 2. Planned Treasury, Payment-Rail & Reconciliation Extensions (`[PLANNED / GAP]` — Integrated from Tasks 2 & 3)

While Section 1 documents the **as-built** `Slices 0–3` system, the architecture was deliberately structured with Clean Architecture port boundaries and schema isolation so that enterprise payment rails, bank controls, and 3-way cash reconciliation (**Task 2:** [SPEC-payment-rails-and-reconciliation.md](SPEC-payment-rails-and-reconciliation.md)) can be added incrementally across four vertical slices (**Task 3:** `slice-05` through `slice-08`) with **zero cross-module coupling violations** against `DependencyRuleTests.cs`.

### 2.1 How Planned Slices (`Slices 5–8`) Plug Into Existing Core Seams

```mermaid
flowchart LR
    subgraph AsBuilt["As-Built Core Seams (Slices 0–3)"]
        RO["payments.renewal_orders &<br/>payments.renewal_invoices"]
        AUD["AuditSaveChangesInterceptor -> ops.audit_entries<br/>+ IExceptionTicketService -> ops.exception_tickets"]
        DOC["IDocumentAttachmentRecorder -> AzureBlobStorageService"]
        SFTP["atmoz/sftp (infra/docker-compose.yml)"]
        UI["Angular 22: /renewals & /ops"]
    end

    subgraph Planned["Planned Treasury & Rail Extensions (Slices 5–8)"]
        S5["Slice 5: Card & ACH REST APIs<br/>IPaymentRailAdapter + IWebhookSignatureVerifier<br/>(Tokenized Vault, Auth/Capture, CCD/CTX, R01/R02/R29)"]
        S6["Slice 6: NACHA & Virtual Card SFTP<br/>IBatchFileGenerator + IPgpCryptoService + IBankSftpTransport<br/>(94-char NACHA, PGP Key Vault, SHA-256, 2-Stage Ack)"]
        S7["Slice 7: Positive Pay Controls<br/>Outbound Issue/ACH Rules + Inbound Exceptions<br/>(Dual-Control PAY Override + T-15m Fail-Closed RETURN)"]
        S8["Slice 8: BAI2 & 3-Way Cash Reconciliation<br/>IBai2StatementParser + ThreeWayCashReconciliationEngine<br/>(01..99 Validation, Tolerance Variance, Suspense Ledger)"]
    end

    S5 --> RO & AUD & UI
    S6 --> RO & SFTP & AUD & UI
    S7 --> RO & SFTP & AUD & UI
    S8 --> RO & DOC & SFTP & AUD & UI
```

### 2.2 Planned Port Interfaces, Background Workers & Schema Deltas

All 12 planned database tables remain strictly inside the **`payments` PostgreSQL schema** (keeping `tenancy`, `docketing`, and `ops` schemas unchanged; cross-module audit and exception flows continue through `IAuditEntryWriter`, `IExceptionTicketService`, `IDocumentAttachmentRecorder`, and `BuildingBlocks` integration events):

| Planned Slice & Plan File | Spec Section | New `Payments.Application` Ports & Workers | Planned `payments.*` Tables & Columns | New `NetArchTest` / Security Guardrails |
| :--- | :---: | :--- | :--- | :--- |
| **[Slice 5: Card & ACH REST APIs](../plans/slice-05-card-and-ach-api-rails.md)** **`[IMPLEMENTED]`** | [§1.1, §1.3, §1.5](SPEC-payment-rails-and-reconciliation.md) | Promoted to Section 1 (`IPaymentRailAdapter`, `IWebhookSignatureVerifier`, `MockCardPaymentRailAdapter`, `MockAchApiRailAdapter`, `CheckPaymentRailStatusConsumer`, `InvoiceFundedConsumer`) | Promoted to Section 1 (`4` tables added in `AddCardAndAchApiRails`) | Enforced in `DependencyRuleTests.cs` (`DomainAndApplication_DoNotExposeRawPaymentCardOrAccountProperties` + `PaymentsApplication_DoesNotDependOnHttpClientOrCryptoXml`). |
| **[Slice 6: NACHA & Virtual Card SFTP](../plans/slice-06-nacha-and-virtual-card-sftp.md)** **`[IMPLEMENTED]`** | [§1.2, §1.4, §1.5](SPEC-payment-rails-and-reconciliation.md) | Promoted to Section 1 (`NachaFileGenerator`, `VirtualCardBatchFileGenerator`, `PgpCryptoService`, `SshNetBankSftpTransport`, `DisbursementBatchEndpoints`) | Promoted to Section 1 (`2` tables added in `AddNachaAndVirtualCardBatches`) | Enforced in `DependencyRuleTests.cs` (`Org.BouncyCastle` & `Azure.Security.KeyVault` restricted to `Infrastructure`). |
| **[Slice 7: Positive Pay Controls](../plans/slice-07-positive-pay-controls.md)** **`[IMPLEMENTED]`** | [§2.1](SPEC-payment-rails-and-reconciliation.md) | Promoted to Section 1 (`PositivePayIssueFileGenerator`, `PositivePayDecisionFileGenerator`, `PositivePayEndpoints`, `TimeProvider`) | Promoted to Section 1 (`2` tables added in `AddPositivePayControls`) | Dual-control separation of duties (`SEPARATION_OF_DUTIES_VIOLATION`) + T-15m fail-closed `AUTO_RETURNED_AT_CUTOFF`. |
| **[Slice 8: BAI2 & 3-Way Cash Recon](../plans/slice-08-bai2-three-way-reconciliation.md)** **`[IMPLEMENTED]`** | [§2.2](SPEC-payment-rails-and-reconciliation.md) | Promoted to Section 1 (`AnsiBai2StatementParser`, `ThreeWayCashReconciliationEngine`, `Bai2ReconciliationEndpoints`) | Promoted to Section 1 (`5` tables + `cash_reconciliation_status` added in `AddBai2AndThreeWayReconciliation`) | Fail-closed `03`/`49`/`98`/`99` trailer validation; explicit `VarianceJournalLine` for `<= 2_500L` fees; Suspense routing for unmatched cash. |

### 2.3 Maintenance Rule for This LLD

As each vertical slice (`Slice 4` through `Slice 8`) passes the 5-stage delivery loop (`01-planner` -> `02-builder` -> `03-reviewer` -> `04-qa` -> `05-deployer`), its implemented types, migrations, endpoints, and diagrams will be promoted from Section 2 (Planned Extensions) into Section 1 (As-Built) so this document remains an accurate live map of the codebase.
