# Low-Level Design (LLD): Core Modular Monolith, Payment Rails & Bank Reconciliation

> [!NOTE]
> **Reference Architecture Disclaimer:** This repository and Low-Level Design document describe a **non-commercial educational and reference architecture prototype** modeled on the IP & trademark renewal domain. All Patent & Trademark Office (PTO) integrations, payment processor tokens, SFTP bank feeds, NACHA batches, Positive Pay files, and BAI2 statements are simulated for engineering demonstration. Nothing in this repository is a commercial SaaS product or competitor to businesses operating in the IP management or treasury domains.

---

## Document Conventions & Implementation Status Legend

Every component, database table, port interface, message contract, and workflow in this LLD carries an explicit implementation tag reflecting the exact state of the repository as inspected across `backend/`, `frontend/`, `infra/`, and `docs/`:

| Status Tag | Meaning in Current Repository (`Slices 0–3` Built, `Slice 4` Planned) |
| :--- | :--- |
| **`[IMPLEMENTED]`** | Exists in `backend/`, `frontend/`, or `infra/` today, compiles under `.NET 11` (`TreatWarningsAsErrors=true`) and `Angular 22` (`strict: true`), and is verified by the 92-test suite (`39` Unit + `30` `NetArchTest` + `14` Testcontainers Integration + `9` Vitest). |
| **`[PARTIAL / BASELINE]`** | Foundational hook or simplified 2-way baseline exists today (e.g., `PaymentMethodSummary` token metadata on `Subscription`, unencrypted CSV upload in `MockBulkPtoAdapter`, 2-way PTO receipt matching in `ReconcileReceiptCommand`), designed to be extended without breaking Clean Architecture. |
| **`[PLANNED / GAP]`** | Target enterprise payment-rail or treasury-control capability designed in Sections 2 & 3 and scheduled into concrete vertical slices (`Slices 5–8`) in Section 4. **Zero production code exists for these items yet.** |

### Non-Negotiable Architectural & Financial Invariants (Enforced Across All Sections)

1. **Tenant Isolation (`tenant_id` Everywhere):** Every tenant-owned table includes `tenant_id uuid NOT NULL`, every repository query filters by `tenant_id`, and every EF Core `DbContext` applies fail-closed global query filters (`_requestContext.TenantId.HasValue && e.TenantId == _requestContext.TenantId.Value`).
2. **Integer Minor Units Only (`Money`):** All monetary quantities use `IpPlatform.BuildingBlocks.Domain.Money` (`long AmountMinorUnits`, `string Currency`). `float` and `double` properties are banned across all Domain and Application assemblies by `DependencyRuleTests.DomainAndApplication_DoNotExposeFloatOrDoubleProperties`.
3. **Golden Rule #1 — No Silent Payments:** Outbound PTO or bank disbursement is rejected unless `IP_MANAGER` explicitly recorded `INSTRUCTED_PAY` **and** `FINANCE_APPROVER` explicitly transitioned the order to `APPROVED`.
4. **Golden Rule #2 — "Sent" Is Not "Paid":** Synchronous HTTP `200`/`202` responses or SFTP file drops never mark an obligation `CONFIRMED_PAID`. Finality requires verified counterparty receipt (`ReconcileReceiptCommand`) and, in target treasury state (Section 3.2), 3-way BAI2 cash settlement matching.
5. **Golden Rule #3 — Never Auto-Retry Timeouts:** Network timeouts (`TimeoutException`, HTTP `408`/`504`, missing SFTP ack) transition the transaction to `AWAITING_CONFIRMATION` (never blind re-submission) and trigger read-only status inquiry or Platform Ops triage. Controlled retries explicitly increment `AttemptCount` and mint a new `IdempotencyKey` (`{orderId:N}:{attempt}`).
6. **Golden Rule #4 — Immutable Audit History:** `AuditSaveChangesInterceptor` captures `before_json` and `after_json` snapshots inside the caller's PostgreSQL transaction into `ops.audit_entries`, where trigger `trg_audit_entries_immutable` blocks `UPDATE` and `DELETE` at the database engine layer.
7. **Golden Rule #5 — Honest Accounting Separation:** Software subscription fees (`SUBSCRIPTION` on `tenancy.software_invoices`) are strictly separated from transactional renewal invoices (`payments.renewal_invoices`), which itemize `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE`.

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
  - MassTransit Consumers (`Messaging/PaymentsConsumers.cs`): `DocketEventVerifiedConsumer`, `RenewalApprovedConsumer` (bound to explicit queue `renewals-dispatch` matching KEDA `ScaledObject`), `CheckPtoStatusConsumer`.

#### 1.3.4 `OpsAudit` Bounded Context (`backend/src/Modules/OpsAudit/`)

- **Domain (`IpPlatform.Modules.OpsAudit.Domain`):**
  - Aggregates: `AuditEntry` (insert-only, zero mutator methods), `ExceptionTicket` (`OPEN` -> `RESOLVED`).
  - Value Objects & Enums: `ActorContext`, `SlaPriorityCalculator` (`<= 7` days to `DueDate` -> `CRITICAL`; `<= 30` days -> `HIGH`; `<= 60` days -> `MEDIUM`; `> 60` days -> `LOW`), `ExceptionCategory` (`PTO_TIMEOUT`, `HTTP_ERROR`, `INSUFFICIENT_FUNDS`, `PARTIAL_BATCH_FAILURE`, `FEE_VARIANCE`, `AGENT_PENDING_RECEIPT`).
- **Application & Infrastructure:**
  - `ListExceptionsQuery`, `OpsAuditDbContext`, `SqlAuditEntryWriter` (raw parameterized `NpgsqlCommand` `INSERT INTO ops.audit_entries` reusing active `DbConnection` + `DbTransaction`), `ExceptionTicketService`, migrations `20261225172118_InitialOpsAudit` (with PL/pgSQL trigger `trg_audit_entries_immutable`) and `20261225193308_AddExceptionTickets`.

---

### 1.4 PostgreSQL 16 Physical Schema, Constraints & Fail-Closed Query Filters (`[IMPLEMENTED]`)

All 16 tables live in a single PostgreSQL 16 database (`ip_platform`) partitioned across 4 schema namespaces (`tenancy`, `docketing`, `payments`, `ops`). Foreign keys never cross schema boundaries.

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
| `payments.outbox_messages` | `id` (`uuid`) | `ix_payments_outbox_unprocessed`, `ix_payments_outbox_tenant_id` | — | `TenantId == ctx.TenantId` (`IgnoreQueryFilters()` in `OutboxRelayWorker`) |
| `ops.audit_entries` | `id` (`uuid`) | `ix_audit_entries_tenant_occurred` (`tenant_id ASC, occurred_at_utc DESC`), `ix_audit_entries_tenant_id` | Trigger `trg_audit_entries_immutable` -> `ops.prevent_audit_mutation()` blocks `UPDATE`/`DELETE` | Explicit `Where(x => x.TenantId == tenantId)` in `AuditEntryRepository` |
| `ops.exception_tickets` | `id` (`uuid`) | `ix_exception_tickets_tenant_status_due` (`tenant_id, status, due_date`), `ix_exception_tickets_tenant_id` | — | Explicit `Where(x => x.TenantId == tenantId)` in `ExceptionTicketRepository` & `ExceptionTicketService` |

> [!IMPORTANT]
> **Minor As-Built Observations in `Host.Api` (`[IMPLEMENTED]` vs. Target Hardening):**
> 1. `OutboxRelayWorker` (`backend/src/Host.Api/Workers/OutboxRelayWorker.cs`) currently polls `DocketingDbContext.OutboxMessages` and `PaymentsDbContext.OutboxMessages` every `250 ms` (batch size `25`, max retries `10`). `TenancyDbContext.OutboxMessages` persists `TenantOnboardedIntegrationEvent` atomically during `POST /api/v1/tenants` but has no downstream consumer yet and is not currently polled by `OutboxRelayWorker`.
> 2. `Program.cs` currently configures `x.UsingRabbitMq(...)` unconditionally, whereas `infra/helm/ip-platform/values-aks.yaml` passes `Messaging__Transport=AzureServiceBus` and `ConnectionStrings__ServiceBus`. Adding the `if (transport == "AzureServiceBus") x.UsingAzureServiceBus(...)` conditional branch in `Program.cs` is tracked in the Gap Matrix (Section 4).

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

## 2. Deep-Dive: Payment Transactions (Credit Card & ACH — API & File Transfers)

### 2.0 Architectural Context: Where Real Payment Rails Fit in the Modular Monolith

In the currently built prototype (`Slices 0–3`), money movement is modeled at the **PTO counterparty obligation layer**:
- `Tenancy` (`[PARTIAL / BASELINE]`) records `PaymentMethodSummary` (`Brand`, `Last4`, `ExternalToken`) during onboarding and issues `SoftwareInvoice` in status `ISSUED`, without charging a payment gateway.
- `Payments` (`[PARTIAL / BASELINE]`) dispatches renewal obligations to 3 simulated PTO channels (`MockApiPtoAdapter`, `MockBulkPtoAdapter` unencrypted CSV, `MockAgentPtoAdapter`) and issues `RenewalInvoice` in status `ISSUED`.

In a full enterprise treasury architecture (`[PLANNED / GAP]`), the **`Payments` Bounded Context** orchestrates two distinct financial flows while preserving strict schema isolation (`payments.*` tables only; cross-module interaction via `BuildingBlocks` events):

1. **Inbound Customer Funding / Collection Rails** (charging the Tenant's verified **Credit Card** or **Corporate ACH Debit** instrument to fund `SoftwareInvoice` and `RenewalInvoice` / pre-funded renewal escrow).
2. **Outbound Counterparty Disbursement Rails** (paying government PTOs, domestic clearing banks, and foreign IP law firms via **REST Card/ACH APIs**, **Commercial Virtual Card Batch SFTP files**, or **94-char NACHA `CCD`/`CTX` SFTP batches**).

```mermaid
flowchart LR
    subgraph Inbound["Inbound Tenant Collection Rails (Planned)"]
        CC_API["Credit Card REST API<br/>(Tokenized Auth + Capture + HMAC Webhooks)"]
        ACH_API["ACH Debit REST API<br/>(Verified Bank Token + CCD Debit + R-Code Webhooks)"]
    end

    subgraph Core["Payments Bounded Context (payments schema)"]
        PI["PaymentInstruction Aggregate<br/>(IdempotencyKey + Rail State Machine)"]
        RO["RenewalOrder & RenewalInvoice<br/>(Implemented Baseline)"]
    end

    subgraph Outbound["Outbound PTO / Vendor Disbursement Rails (Planned)"]
        VC_SFTP["Commercial Virtual Card Batch<br/>(PGP CSV over SFTP + Settlement Ack)"]
        NACHA_SFTP["NACHA CCD / CTX Batch<br/>(94-Char Fixed-Width + PGP + SHA-256 over SFTP)"]
    end

    CC_API & ACH_API --> PI
    RO <--> PI
    PI --> VC_SFTP & NACHA_SFTP
```

---

### 2.1 Credit Card via REST API (`[PLANNED / GAP]`)

#### A. Tokenization & PCI-DSS SAQ-A Scope Reduction
- **Zero Raw Cardholder Data (CHD) Rule:** The Angular 22 SPA (`frontend/`) and `.NET 11` API (`Host.Api`) **never** receive, log, serialize, or store raw Primary Account Numbers (PAN), CVV/CVC security codes, or full magnetic-stripe data.
- **Tokenization Flow:**
  1. In Angular 22 (`/onboarding` or `/renewals/payment-methods`), an embedded gateway iframe / Hosted Fields SDK exchanges raw card details directly with the PCI-DSS Level 1 processor vault and returns a single-use setup token (`seti_tok_*`).
  2. `Host.Api` exchanges `seti_tok_*` via `IPaymentRailAdapter` for a reusable vault customer/payment-method token (`pm_cc_9f8e7d6c5b4a`) plus non-sensitive display metadata (`brand: "VISA"`, `last4: "4242"`, `exp_month: 12`, `exp_year: 2029`, `fingerprint_sha256`).
  3. Only `pm_cc_*`, `brand`, `last4`, and expiry month/year are persisted in `payments.tenant_payment_instruments`. A `NetArchTest` rule and FluentValidation regex reject any field or string matching a 13–19 digit Luhn PAN sequence.

#### B. Two-Phase Auth vs. Capture Lifecycle
Separating **Authorization** (placing a ring-fenced hold on tenant credit limit at `ApproveRenewalCommand`) from **Capture** (settling funds once the PTO dispatch succeeds or invoice settles) eliminates refund churn and FX double-conversion if an upstream validation rejects the order prior to PTO submission:

```mermaid
stateDiagram-v2
    [*] --> CREATED: Finance Approves / Invoice Due
    CREATED --> AUTHORIZING: POST /v1/payment_intents (capture_method=manual)
    AUTHORIZING --> AUTHORIZED: HTTP 200 (status=requires_capture, auth_code)
    AUTHORIZING --> DECLINED: Hard/Soft Decline (402 card_declined)
    AUTHORIZING --> AWAITING_GATEWAY_CONFIRMATION: HTTP Timeout / 504 (Golden Rule #3)
    AWAITING_GATEWAY_CONFIRMATION --> AUTHORIZED: Read-Only GET Inquiry / Webhook confirms hold
    AWAITING_GATEWAY_CONFIRMATION --> FAILED_UNCONFIRMED: Inquiry confirms never created
    AUTHORIZED --> CAPTURING: POST /v1/payment_intents/{extId}/capture
    AUTHORIZED --> VOIDED: Cancel / 7-Day Auth Expiry
    CAPTURING --> CAPTURED: Webhook payment_intent.succeeded (HMAC verified)
    CAPTURING --> AWAITING_GATEWAY_CONFIRMATION: Capture Timeout
    CAPTURED --> DISPUTED: Webhook charge.dispute.created (Chargeback)
    DISPUTED --> DISPUTE_WON: Webhook charge.dispute.closed (won)
    DISPUTED --> DISPUTE_LOST: Webhook charge.dispute.closed (lost)
```

- **Authorization Expiry Guard:** Standard Visa/Mastercard authorizations expire after 7 calendar days (`auth_expires_at_utc`). If a `BULK_CSV` or `LOCAL_AGENT` disbursement remains pending past `T+5 days`, a background worker alerts `PLATFORM_OPS` before hold expiration rather than silently re-authorizing a duplicate hold.

#### C. Strict `Idempotency-Key` Enforcement
Every mutating REST call (`Authorize`, `Capture`, `Void`) derives a deterministic phase-scoped key from `IdempotencyKey`:
- Format: `{paymentInstructionId:N}:{phase}:{attemptNumber}` (e.g., `01945f2a8b1c7d3e9f00112233445566:AUTH:1` and `01945f2a8b1c7d3e9f00112233445566:CAPTURE:1`).
- Enforced at **both** boundaries:
  1. **Database Unique Constraint:** `ux_rail_attempts_tenant_idempotency` on `payments.payment_rail_attempts (tenant_id, idempotency_key)` prevents concurrent worker threads from issuing duplicate calls.
  2. **Outbound HTTP Header:** Passed verbatim as `Idempotency-Key: <value>` to the card gateway so network-level retries of an already-received payload return the cached gateway response.

#### D. HMAC-SHA256 Webhook Verification & Replay Protection
Card gateways confirm final capture, asynchronous 3DS2 completion, and chargebacks via signed HTTP webhooks (`POST /api/v1/webhooks/payments/card` — public ingress excluded from `X-Tenant-Id` header middleware, authenticated exclusively by cryptographic signature):

1. Read raw UTF-8 request body bytes (`HttpContext.Request.EnableBuffering()` — never re-serialize parsed JSON, which breaks canonical byte order).
2. Parse `X-Gateway-Timestamp` (Unix epoch seconds) and `X-Gateway-Signature` (`v1=<64-char-hex>`).
3. **Replay Window Check:** Reject with `401 Unauthorized` if `|DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp| > 300` (5-minute tolerance).
4. **Constant-Time HMAC Comparison:** Compute `HMACSHA256(webhookSigningSecretBytes, Encoding.UTF8.GetBytes($"{timestamp}.{rawBody}"))` and compare using `CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes)` (supports dual active secrets during Key Vault key rotation).
5. **Idempotent Inbox Deduplication:** Insert `(provider, provider_event_id, payload_sha256, received_at_utc)` into `payments.inbound_webhook_events` (`UNIQUE (provider, provider_event_id)`). Duplicate webhook deliveries short-circuit with `200 OK`.

#### E. Declines, Timeouts & Chargebacks
- **Declines (`DECLINED`):** Classified into **Hard Declines** (`stolen_card`, `invalid_account`, `pickup_card` -> immediately mark `TenantPaymentInstrument` `INVALIDATED`, open `HIGH` `ExceptionTicket`, never retry) vs. **Soft Declines** (`insufficient_funds`, `issuer_unavailable`, `processing_error` -> mark attempt `DECLINED`, surface to `FINANCE_APPROVER` / `PLATFORM_OPS` for explicit `CONTROLLED_RETRY` with incremented attempt number).
- **Timeouts (`AWAITING_GATEWAY_CONFIRMATION`):** Strictly follows **Golden Rule #3**. On `TaskCanceledException` / `HttpRequestException` / HTTP `502`/`503`/`504`, commit `AWAITING_GATEWAY_CONFIRMATION`, enqueue `CheckPaymentRailStatusIntegrationEvent`, and query `GET /v1/payment_intents?idempotency_key=...` before allowing any retry.
- **Chargebacks (`DISPUTED`):** On `charge.dispute.created`, transition `PaymentInstruction` to `DISPUTED`, record dispute fee (`dispute_fee_minor_units`) + disputed principal in `ops.audit_entries`, open a `CRITICAL` `ExceptionTicket` containing the linked SHA-256 `RenewalOrder` approval trail and PTO `ReceiptDocumentId` as compelling evidence, and block new automated dispatches for that tenant until `PLATFORM_OPS` reviews.

#### F. Concrete JSON Payloads (Credit Card REST API)

**Outbound Authorization Request (`POST /v1/payment_intents`):**
```json
{
  "amount_minor_units": 175000,
  "currency": "USD",
  "capture_method": "manual",
  "payment_method_token": "pm_cc_9f8e7d6c5b4a",
  "statement_descriptor": "IP RENEWAL US10987654",
  "metadata": {
    "tenant_id": "01945f10-3a2b-7c00-8000-000000000001",
    "payment_instruction_id": "01945f2a-8b1c-7d3e-9f00-112233445566",
    "renewal_order_id": "01945f20-4c91-7a11-9100-223344556677",
    "idempotency_key": "01945f2a8b1c7d3e9f00112233445566:AUTH:1"
  }
}
```

**Inbound HMAC-Signed Capture Webhook (`POST /api/v1/webhooks/payments/card`):**
```json
{
  "event_id": "evt_01945f30aabbccddeeff0011",
  "event_type": "payment_intent.captured",
  "occurred_at_utc": "2026-12-26T14:22:10Z",
  "data": {
    "external_transaction_id": "pi_3Qxyz9988776655",
    "idempotency_key": "01945f2a8b1c7d3e9f00112233445566:CAPTURE:1",
    "tenant_id": "01945f10-3a2b-7c00-8000-000000000001",
    "authorized_amount_minor_units": 175000,
    "captured_amount_minor_units": 175000,
    "processor_fee_minor_units": 5105,
    "net_settled_minor_units": 169895,
    "currency": "USD",
    "network_auth_code": "847291",
    "card_last4": "4242"
  }
}
```

---

### 2.2 Credit Card via File Transfer (Commercial / Virtual Card Batch Settlement) (`[PLANNED / GAP]`)

Many foreign IP law firms and regional patent agents accept commercial card payments at exact invoice amounts without exposing an API. Treasury programs use **Single-Use Virtual Cards (SUAs)** issued in nightly SFTP batch files to the corporate card issuing bank.

#### A. End-to-End SFTP Virtual Card Batch Lifecycle
1. **Batch Cut & Assembly:** `DispatchVirtualCardBatchCommand` queries all `APPROVED` outbound instructions routed to `PaymentRail.VIRTUAL_CARD_BATCH`, locks them in a single transaction (`BATCHED`), and assigns a deterministic `BatchId` (`VCB-20261226-001`).
2. **Deterministic Pipe-Delimited Settlement File Generation:** `IBatchFileGenerator<VirtualCardBatchInstruction>` generates the UTF-8 (`LF`) batch payload using integer minor units only—zero floating-point formatting.
3. **PGP Encryption + Detached SHA-256 Checksum:**
   - Plaintext payload is SHA-256 hashed (`plaintext_sha256`), then encrypted using the Issuing Bank's PGP RSA-4096/Ed25519 public key and signed with the Platform's PGP private key loaded ephemerally in memory from **Azure Key Vault** (`IPgpCryptoService`).
   - Ciphertext is hashed (`ciphertext_sha256`) and paired with a `.sha256` sidecar file. Plaintext bytes are zeroed in memory (`CryptographicOperations.ZeroMemory`) and **never written to local disk**.
4. **Atomic SFTP Upload:** Uploaded via `IBankSftpTransport` (`SSH.NET 2026.0.1`) to `/outbound/vcard/.tmp/VCARD_ISSUANCE_20261226_150000_VCB20261226001.psv.pgp.part`, renamed atomically to `/outbound/vcard/VCARD_ISSUANCE_20261226_150000_VCB20261226001.psv.pgp`, followed by the `.sha256` sidecar. Status transitions to `AWAITING_CONFIRMATION`.
5. **Inbound Pickup & Reconciliation:** A scheduled poller reads `/inbound/vcard/settlement/`, verifies PGP signature + SHA-256 checksum, matches each `D` (Detail) settlement record back to `IdempotencyKey`, and flags partial clears, expired virtual cards, or merchant amount mismatches (`FEE_VARIANCE`) into `ops.exception_tickets`.

#### B. Sample Commercial Virtual Card Batch File Layout (Plaintext Before PGP)

```text
H|VCB-20261226-001|20261226|150000|IP_PLATFORM_TREASURY|USD|2|420000
D|1|01945f204c917a119100223344556677:1|01945f10-3a2b-7c00-8000-000000000001|VEN-JP-TOKYO-LAW|8111|225000|USD|2026-12-26|2027-01-25|EXACT_MATCH|JP-PAT-2021-554433|ANNUITY_YEAR_5
D|2|01945f2099887766554433221100ffee:1|01945f10-3a2b-7c00-8000-000000000001|VEN-AU-SYDNEY-IP|8111|195000|USD|2026-12-26|2027-01-25|EXACT_MATCH|AU-TM-2016-998811|TM_RENEWAL_10Y
T|VCB-20261226-001|2|420000|8f4e2b1c9a0d7e6f5c4b3a29182736455463728190abcdef1234567890abcdef
```

- **Header (`H`):** `RecordType|BatchId|FileDate(yyyyMMdd)|FileTime(HHmmss)|OriginatorId|Currency|RecordCount|ControlTotalMinorUnits`
- **Detail (`D`):** `RecordType|SeqNo|IdempotencyKey|TenantId|PayeeVendorId|AllowedMcc(8111=Legal)|ExactCapMinorUnits|Currency|ValidFrom|ValidUntil|ToleranceMode|OfficialNumber|WindowLabel`
- **Trailer (`T`):** `RecordType|BatchId|RecordCount|ControlTotalMinorUnits|DetailLinesSha256`

---

### 2.3 ACH via REST API (`[PLANNED / GAP]`)

#### A. Bank Account Verification (Micro-Deposits & Instant Open-Banking Token)
Before an ACH instrument can originate B2B debits or credits, `TenantPaymentInstrument` enforces a strict verification state machine (`UNVERIFIED` -> `MICRO_DEPOSITS_SENT` -> `VERIFIED` | `VERIFICATION_LOCKED`):
- **Instant Verification Path:** Client-side open-banking link returns a processor-verified bank token (`ba_tok_778899aabbcc`), ABA routing checksum (9-digit ABA mod-10 validation: `(3*(d1+d4+d7) + 7*(d2+d5+d8) + (d3+d6+d9)) % 10 == 0`), account `last4`, and account ownership match -> immediately `VERIFIED`.
- **Mock Micro-Deposit Path:** System dispatches two deterministic minor-unit test credits (`1`–`99` cents, e.g., `32` and `45` minor units) with an immediately offsetting `77`-cent debit. `COMPANY_ADMIN` or `FINANCE_APPROVER` submits the two integer amounts via `POST /api/v1/payment-instruments/{id}/verify-microdeposits`. After **3 failed guesses**, the instrument transitions permanently to `VERIFICATION_LOCKED` and logs an `ops.audit_entries` security event.

#### B. B2B NACHA Standard Entry Class (SEC) Codes: `CCD` vs. `CTX`
Consumer SEC codes (`PPD`, `WEB`) carry a **60-day consumer unauthorized return window** and are **forbidden** on this B2B platform. Every corporate ACH transaction enforces:
- **`CCD` (Corporate Credit or Debit):** Used for single-invoice subscription collection (`SoftwareInvoice`) or single-order renewal funding/disbursement. Carries up to **one** `05` Addenda record (80 chars) containing the `InvoiceNumber` and `IdempotencyKey`.
- **`CTX` (Corporate Trade Exchange):** Used when settling multiple `RenewalOrder`s or multi-line itemized disbursements to a domestic patent clearinghouse/agent in one lump-sum ACH transfer, carrying **up to 9,999** Addenda records formatted as ANSI ASC X12 `820` Payment Order/Remittance segments.

#### C. Asynchronous T+1 / T+2 Settlement Lifecycle & Return Codes (`R01`, `R02`, `R29`, NOCs)
ACH is **not** a real-time finality rail: an ODFI (Originating Depository Financial Institution) REST API `202 Accepted` only means the entry was queued for the next FedACH / EPN clearing window. Even after provisional T+1/T+2 settlement, the RDFI (Receiving bank) may transmit an **ACH Return (`Rxx`)** within the corporate return cutoff window!

```mermaid
stateDiagram-v2
    [*] --> QUEUED: Verified CCD/CTX Instruction
    QUEUED --> ACCEPTED_BY_ODFI: POST /v1/ach/transfers -> 202 Accepted
    QUEUED --> AWAITING_GATEWAY_CONFIRMATION: HTTP Timeout (Golden Rule #3)
    ACCEPTED_BY_ODFI --> SUBMITTED_TO_ACH_NETWORK: Window Cutoff Passed
    SUBMITTED_TO_ACH_NETWORK --> SETTLED_PROVISIONAL: T+1 / T+2 Settlement Webhook
    SETTLED_PROVISIONAL --> FINALIZED: T+3 Corporate Return Window Elapsed + BAI2 16 Match
    SUBMITTED_TO_ACH_NETWORK --> RETURNED: RDFI Return (R01, R02, R03, R29)
    SETTLED_PROVISIONAL --> RETURNED: Late Return Reversal Within Window
```

| Code | Type | NACHA Meaning | Deterministic Platform Action (`Payments` + `OpsAudit`) |
| :---: | :--- | :--- | :--- |
| **`R01`** | Return | Insufficient Funds | Mark `PaymentInstruction` `RETURNED`, keep `TenantPaymentInstrument` `VERIFIED`, open `HIGH` `ExceptionTicket` (`INSUFFICIENT_FUNDS`); allow **at most 2 NACHA-compliant re-initiation attempts** via `CONTROLLED_RETRY`. |
| **`R02`** | Return | Account Closed | Mark `PaymentInstruction` `RETURNED`, immediately revoke `TenantPaymentInstrument` -> `INVALIDATED` (block all future originations), open `CRITICAL` `ExceptionTicket`. |
| **`R03` / `R04`** | Return | No Account / Invalid Account Number | Mark `RETURNED`, revoke instrument -> `INVALIDATED`, open `CRITICAL` `ExceptionTicket`. |
| **`R29`** | Return | **Corporate Customer Advises Not Authorized** *(B2B corporate debit block / missing ACH Debit Filter allowlist)* | Mark `RETURNED`, suspend instrument -> `DEBIT_FILTER_BLOCKED`, surface our Company ID (`1999999999`) to Tenant Finance so they allowlist it in their bank's ACH Positive Pay filter; **zero auto-retry** (NACHA rules forbid re-originating `R29` without fresh authorization!). |
| **`C01`–`C03`** | NOC | Notification of Change (Incorrect Account / Routing / Both) | Transaction **settles normally** (do NOT re-charge!), create `MEDIUM` `OpsAudit` ticket and flag instrument for vault token update within 6 banking days per NACHA rules. |

#### D. Concrete JSON Payloads (ACH REST API)

**Outbound Corporate `CCD` ACH Request (`POST /v1/ach/transfers`):**
```json
{
  "amount_minor_units": 375000,
  "currency": "USD",
  "direction": "DEBIT",
  "sec_code": "CCD",
  "company_id": "1999999999",
  "company_entry_description": "IP RENEWAL",
  "bank_account_token": "ba_tok_778899aabbcc",
  "effective_date": "2026-12-28",
  "addenda_05": "INV*REN-20261226-445566778899*ORD*01945f20-4c91-7a11\\",
  "idempotency_key": "01945f2a8b1c7d3e9f00112233445566:ACH:1"
}
```

**Inbound ACH `R29` Return Webhook (`POST /api/v1/webhooks/payments/ach`):**
```json
{
  "event_id": "evt_ach_ret_0194641122334455",
  "event_type": "ach.transfer.returned",
  "occurred_at_utc": "2026-12-29T13:05:44Z",
  "data": {
    "external_transfer_id": "ach_99881122334455",
    "idempotency_key": "01945f2a8b1c7d3e9f00112233445566:ACH:1",
    "trace_number": "021000020000001",
    "sec_code": "CCD",
    "amount_minor_units": 375000,
    "currency": "USD",
    "return_code": "R29",
    "return_description": "Corporate Customer Advises Not Authorized",
    "original_effective_date": "2026-12-28",
    "return_settlement_date": "2026-12-29"
  }
}
```

---

### 2.4 ACH via SFTP File Transfer (Fixed-Width 94-Character NACHA) (`[PLANNED / GAP]`)

Direct treasury integration with Tier-1 commercial banks (ODFIs) transmits **fixed-width 94-byte ASCII NACHA files** over SFTP. Every record is **strictly 94 characters**, alphanumeric fields are left-justified space-padded, numeric/amount fields are right-justified zero-padded **integer cents**, and total lines in the file are padded with `9999...` lines to a **Blocking Factor of 10**.

#### A. Exact 94-Character NACHA Record Specifications

| Record Type | Name | Key Byte Offsets (`1`-Indexed, Inclusive, Total = `94` Bytes) |
| :---: | :--- | :--- |
| **`1`** | **File Header** | `01`: `'1'` \| `02-03`: Priority `01` \| `04-13`: Immediate Dest (`␣` + 9-digit ODFI ABA, e.g. `␣021000021`) \| `14-23`: Immediate Origin (`1` + 9-digit Tax ID) \| `24-29`: File Date `yyMMdd` \| `30-33`: Time `HHmm` \| `34`: File ID Modifier (`A`–`Z`) \| `35-37`: Record Size `094` \| `38-39`: Blocking Factor `10` \| `40`: Format Code `1` \| `41-63`: Dest Bank Name (23) \| `64-86`: Company Name (23) \| `87-94`: Reference Code (8) |
| **`5`** | **Batch Header** | `01`: `'5'` \| `02-04`: Service Class (`200` Mixed, `220` Credits, `225` Debits) \| `05-20`: Company Name (16) \| `21-40`: Discretionary Data (20) \| `41-50`: Company ID (10) \| `51-53`: SEC Code (`CCD` or `CTX`) \| `54-63`: Entry Description (`IP RENEWAL`, 10) \| `64-69`: Descriptive Date (6) \| `70-75`: Effective Entry Date `yyMMdd` \| `76-78`: Settlement Date (`␣␣␣`) \| `79`: Originator Status `'1'` \| `80-87`: Originating DFI ID (first 8 digits of ODFI ABA) \| `88-94`: Batch Number (`0000001`) |
| **`6`** | **Entry Detail** | `01`: `'6'` \| `02-03`: Tx Code (`22` Checking Credit, `27` Checking Debit, `32` Savings Credit, `37` Savings Debit) \| `04-11`: Receiving DFI ID (8-digit ABA prefix) \| `12`: Check Digit (9th ABA digit) \| `13-29`: DFI Account Number (17, left-aligned) \| **`30-39`: Amount in integer cents (10 digits, e.g. `0000175000` = \$1,750.00)** \| `40-54`: Identification Number (15) \| `55-76`: Receiving Company Name (22; for `CTX`, `55-58` holds 4-digit Addenda Count + `59-74` Name + `75-76` Reserved) \| `77-78`: Discretionary Data \| `79`: Addenda Indicator (`'0'` or `'1'`) \| `80-94`: Trace Number (`8-digit ODFI` + `7-digit sequence`) |
| **`7`** | **Addenda (`05`)** | `01`: `'7'` \| `02-03`: Addenda Type `05` \| `04-83`: Payment Related Information (80 chars: `IdempotencyKey`, `InvoiceNumber`, `OfficialNumber`) \| `84-87`: Addenda Sequence (`0001`) \| `88-94`: Entry Detail Sequence (last 7 digits of parent Record `6` Trace Number) |
| **`8`** | **Batch Control** | `01`: `'8'` \| `02-04`: Service Class \| `05-10`: Entry/Addenda Count (6) \| **`11-20`: Entry Hash (rightmost 10 digits of sum of Record `6` cols `04-11` integers)** \| `21-32`: Total Batch Debit Minor Units (12) \| `33-44`: Total Batch Credit Minor Units (12) \| `45-54`: Company ID (10) \| `55-79`: Auth/Reserved (25 spaces) \| `80-87`: Originating DFI ID (8) \| `88-94`: Batch Number (`0000001`) |
| **`9`** | **File Control** | `01`: `'9'` \| `02-07`: Batch Count (6) \| `08-13`: Block Count (`ceil(totalLines / 10)`, 6) \| `14-21`: Total File Entry/Addenda Count (8) \| `22-31`: File Entry Hash (10) \| `32-43`: Total File Debit Minor Units (12) \| `44-55`: Total File Credit Minor Units (12) \| `56-94`: Reserved (39 spaces). Followed by `(10 - (lineCount % 10)) % 10` padding lines of `'9'` repeated 94 times. |

#### B. Concrete Sample 94-Character NACHA `CCD` File (1 Block = 10 Lines, Exact Width & Entry Hash)

Below is a balanced 10-line (`1` block) NACHA `CCD` Credit disbursement batch for **\$1,750.00 (`0000175000` minor units)** to Receiving DFI `07100001` (check digit `3`), Entry Hash `0007100001`, padded with 4 ninety-four-character `9` lines:

```text
101 02100002119999999992612261530A094101JPMORGAN CHASE BANK    IP PLATFORM TREASURY   NACH0001
5220IP PLATFORM TREAB2B PTO DISBURSE    1999999999CCDIP RENEWAL261226261228   1021000020000001
622071000013987654321001     0000175000USPTO FEE ACCT USPTO MAINTENANCE FEES  1021000020000001
705IDEMP*01945f2a8b1c7d3e9f00112233445566:1*PAT*US10987654*WIN*US_MAINT_3_5Y\      00010000001
822000000200071000010000000000000000001750001999999999                         021000020000001
9000001000001000000020007100001000000000000000000175000                                       
9999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999
9999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999
9999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999
9999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999999
```

#### C. File-Naming Convention, PGP Encryption (Azure Key Vault), SHA-256 & Two-Stage SFTP Ack
- **Strict File-Naming Convention:**
  - Encrypted Payload: `NACHA_{SEC}_{ODFI8}_{yyyyMMdd}_{HHmmss}_{FileIdMod}_{BatchGuid8}.ach.pgp` (e.g., `NACHA_CCD_02100002_20261226_153000_A_4c917a11.ach.pgp`).
  - Detached Digest: `NACHA_CCD_02100002_20261226_153000_A_4c917a11.ach.pgp.sha256` (`<64-char-hex>  <filename>`).
  - File ID Modifier (`A`–`Z`, `0`–`9`) increments monotonically per UTC calendar day (`payments.nacha_file_batches` unique constraint `(file_date, odfi_id, file_id_modifier)`) so the ODFI never rejects two same-day files as duplicates.
- **PGP Encryption & Azure Key Vault Key Custody:**
  - Bank PGP public key fingerprint and Platform signing key secret/certificate are stored in **Azure Key Vault** (accessed via AKS Workload Identity `DefaultAzureCredential`, locally simulated with an ephemeral dev keyring).
  - Encrypted in-memory (`AEAD` / AES-256 session cipher + SHA-512 signature digest) before upload to `/outbound/nacha/` via temp-file + atomic SFTP `RenameFile`.
- **Two-Stage Bank SFTP Acknowledgment Handling:**
  1. **Stage 1 — Functional Syntax Ack (`/inbound/nacha/ack/`, SLA `<= 30 min`):** Bank drops an XML/CSV functional acknowledgment (`ACCEPTED`, `PARTIALLY_ACCEPTED`, `REJECTED_SYNTAX`). If `ACCEPTED`, batch moves `UPLOADED_AWAITING_ACK` -> `ACCEPTED_BY_ODFI`. If `REJECTED_SYNTAX` or no ack arrives within 45 minutes, `NachaAckTimeoutWorker` opens a `CRITICAL` `ExceptionTicket` without re-uploading (**Golden Rule #3**).
  2. **Stage 2 — Inbound ACH Return / NOC File (`/inbound/nacha/returns/`, T+1..T+3):** Bank drops return NACHA batches (Service Class `200`/`220`/`225` containing Addenda Type `99` with Return Code `R01`..`R29` and Original Trace Number). Parser matches `OriginalTraceNumber` -> `payments.nacha_batch_entries`, transitions affected entries to `RETURNED`, and triggers the deterministic R-code handler table in Section 2.3.C.

---

### 2.5 Clean Architecture C# Port Interfaces (`[PLANNED / GAP]`)

All new payment-rail abstractions live in `IpPlatform.Modules.Payments.Application.Ports` (`Zero` dependencies on `HttpClient`, `Renci.SshNet`, `BouncyCastle`/PGP, or `Azure.Security.KeyVault`), preserving all existing `NetArchTest` rules:

```csharp
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Application.Ports;

public enum PaymentRail
{
    CREDIT_CARD_API,
    VIRTUAL_CARD_BATCH,
    ACH_API,
    ACH_NACHA_SFTP
}

public enum PaymentDirection
{
    INBOUND_COLLECTION,
    OUTBOUND_DISBURSEMENT
}

public sealed record PaymentRailRequest(
    Guid TenantId,
    Guid PaymentInstructionId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    PaymentRail Rail,
    PaymentDirection Direction,
    IdempotencyKey IdempotencyKey,
    Money Amount,
    string InstrumentToken,
    string? SecCode,
    string StatementDescriptor,
    string RemittanceReference);

public enum PaymentRailOutcome
{
    AuthorizedRequiresCapture,
    CapturedProvisional,
    AcceptedPendingSettlement,
    AwaitingGatewayConfirmation,
    DeclinedSoft,
    DeclinedHard,
    Returned
}

public sealed record PaymentRailResult(
    IdempotencyKey IdempotencyKey,
    PaymentRailOutcome Outcome,
    string? ExternalTransactionId,
    string? NetworkAuthOrTraceNumber,
    Money? ProcessorFee,
    DateTimeOffset? AuthExpiresAtUtc,
    string? FailureOrReturnCode,
    string? FailureDetail);

public interface IPaymentRailAdapter
{
    PaymentRail Rail { get; }

    Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default);

    Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default);

    Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default);

    Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default);
}

public interface IPaymentRailResolver
{
    IPaymentRailAdapter Resolve(PaymentRail rail);
}

public sealed record GeneratedBatchFile(
    string BatchId,
    string PlaintextFileName,
    byte[] PlaintextUtf8Bytes,
    string PlaintextSha256Hex,
    int RecordCount,
    Money ControlTotal,
    string? ControlHash);

public interface IBatchFileGenerator<in TInstruction>
{
    GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<TInstruction> instructions);
}

public sealed record EncryptedBatchPayload(
    string EncryptedFileName,
    byte[] CiphertextBytes,
    string CiphertextSha256Hex,
    string KeyVaultSigningKeyId,
    string RecipientPublicKeyFingerprint);

public interface IPgpCryptoService
{
    Task<EncryptedBatchPayload> EncryptAndSignAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        string recipientKeyAlias,
        CancellationToken ct = default);

    Task<byte[]> DecryptAndVerifySignatureAsync(
        ReadOnlyMemory<byte> ciphertextBytes,
        string expectedSenderKeyAlias,
        CancellationToken ct = default);
}

public interface IBankSftpTransport
{
    Task UploadAtomicWithChecksumAsync(
        string targetDirectory,
        EncryptedBatchPayload payload,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> ListInboundFilesAsync(
        string inboundDirectory,
        string filePattern,
        CancellationToken ct = default);

    Task<byte[]> DownloadAndArchiveAsync(
        string inboundFilePath,
        string archiveDirectory,
        CancellationToken ct = default);
}

public interface IWebhookSignatureVerifier
{
    bool VerifyHmacSha256(
        string provider,
        long unixTimestampSeconds,
        ReadOnlySpan<byte> rawPayloadUtf8,
        string signatureHeaderValue,
        DateTimeOffset nowUtc);
}
```

---

## 3. Bank Controls & Cash Reconciliation (Positive Pay & BAI2) (`[PLANNED / GAP]`)

### 3.1 Positive Pay (Check & ACH Debit Protection)

High-balance treasury disbursement accounts used to pay Patent & Trademark Offices and foreign IP agents are prime targets for **check washing/alteration** (where a physical bank draft required by a legacy jurisdiction is altered) and **unauthorized corporate ACH debits** (where a third party originates an unauthorized `CCD` debit using a leaked account/routing pair). **Positive Pay** enforces a bank-level default-deny firewall over the disbursement account.

#### A. Outbound Positive Pay Issue & ACH Debit Authorization File
Whenever `ApproveRenewalCommand` or a disbursement batch authorizes an outbound check draft or a pre-authorized PTO ACH pull (`USPTO` / `EPO` deposit-account auto-replenishment), `Payments` registers an explicit `PositivePayIssueRecord` in `payments.positive_pay_issues` and transmits an encrypted issue/allowlist file to the bank's SFTP `/outbound/positive-pay/issues/` directory prior to daily cutoff (`17:00 America/New_York`):

```text
H|PPAY-ISS-20261226-01|440099887766|20261226|164500|2|535000
I|CHECK|440099887766|0000104821|ISSUED|2026-12-26|175000|USD|USPTO DIRECTOR OF PATENTS|01945f204c917a119100223344556677:1
I|ACH_DEBIT_RULE|440099887766|1520998877|ACTIVE|2026-12-26|360000|USD|USPTO FEE COLLECTION|01945f20998811223344556677889900:1
T|PPAY-ISS-20261226-01|2|535000|5e1a9d8c7b6f4e3d2c1b0a9f8e7d6c5b4a3f2e1d0c9b8a7f6e5d4c3b2a190817
```

- **Check Positive Pay Fields (`CHECK`):** `AccountNumber`, `CheckSerialNumber` (10 digits), `Action` (`ISSUED` or `VOID`), `IssueDate`, `ExactAmountMinorUnits`, `Currency`, `CanonicalPayeeName`, `IdempotencyKey`. The bank compares **Serial + Amount + Payee Name (Payee Positive Pay)** at presentment.
- **ACH Positive Pay Fields (`ACH_DEBIT_RULE`):** `AccountNumber`, `OriginatingCompanyId` (10-char NACHA Company ID), `Action` (`ACTIVE` or `REVOKE`), `EffectiveDate`, `MaxSingleDebitMinorUnits`, `Currency`, `OriginatorName`, `IdempotencyKey`. Any ACH debit from an unallowlisted Company ID or exceeding `MaxSingleDebitMinorUnits` is automatically suspended by the bank as an exception.

#### B. Inbound Positive Pay Exception Ingestion & Bank Cutoff Decision Workflow
1. **Morning Bank Exception Poll (`08:30 America/New_York`):** `PositivePayExceptionIngestionWorker` polls `/inbound/positive-pay/exceptions/` via `IBankSftpTransport`, verifies PGP signature + SHA-256 checksum, and parses each presented exception (`AMOUNT_MISMATCH`, `PAYEE_NAME_MISMATCH`, `SERIAL_NOT_ISSUED`, `VOIDED_CHECK_PRESENTED`, `UNAUTHORIZED_ACH_COMPANY_ID`, `ACH_MAX_CAP_EXCEEDED`, `DUPLICATE_PRESENTMENT`).
2. **Hard Bank Cutoff Enforcement (`cutoff_at_utc`):** Each `PositivePayException` aggregate computes its exact UTC deadline from the bank's daily decision window (e.g., `14:00 America/New_York` -> `19:00:00Z` EST) and opens a **`CRITICAL`** `ExceptionTicket` in `ops.exception_tickets`.
3. **Dual-Role Guardrail on `PAY` Override:**
   - **`RETURN` Decision (`PLATFORM_OPS` or `FINANCE_APPROVER`):** Instructs the bank to dishonor/return the item (`R29` for ACH or `Refer to Maker` for Check). Safe default; requires mandatory reason notes and writes an immutable `ops.audit_entries` record (`POSITIVE_PAY_DECIDED_RETURN`).
   - **`PAY` Decision (`FINANCE_APPROVER` required; cannot be same actor who created the disbursement):** Permitted **only** if a valid matching `APPROVED` `RenewalOrder` exists and any amount variance is within policy or explicitly approved. Writes `POSITIVE_PAY_DECIDED_PAY` to `ops.audit_entries`.
4. **Fail-Closed Pre-Cutoff Auto-Return (`cutoff - 15 minutes`):** If an exception remains `PENDING_DECISION` 15 minutes prior to bank cutoff (`13:45 America/New_York`), `PositivePayCutoffWatchdogWorker` **automatically defaults the decision to `RETURN`** (aligning with **Golden Rule #1 — No Silent Payments**), transmits the PGP-encrypted decision file to `/outbound/positive-pay/decisions/`, and escalates the audit alert.

```mermaid
sequenceDiagram
    autonumber
    participant Bank as Bank SFTP (/inbound & /outbound/positive-pay)
    participant Worker as PositivePayExceptionIngestionWorker
    participant PayDB as PaymentsDbContext (positive_pay_exceptions)
    participant OpsDB as OpsAuditDbContext (ops.exception_tickets + audit_entries)
    actor Fin as Finance Approver / Platform Ops (/ops)
    participant Watchdog as PositivePayCutoffWatchdogWorker (T-15m)

    Bank-->>Worker: 08:30 ET PGP Exception File (e.g. UNAUTHORIZED_ACH_COMPANY_ID, 395000 USD)
    Worker->>Worker: Decrypt PGP (Key Vault) + Verify SHA-256
    Worker->>PayDB: Insert PositivePayException (Status = PENDING_DECISION, CutoffAtUtc = 19:00Z)
    Worker->>OpsDB: Open CRITICAL ExceptionTicket + Audit (POSITIVE_PAY_EXCEPTION_INGESTED)

    alt Human Decides Before 13:45 ET Cutoff
        Fin->>PayDB: POST /api/v1/ops/positive-pay/{id}/decide { decision: "RETURN" | "PAY", reason }
        PayDB->>OpsDB: Record POSITIVE_PAY_DECIDED_* + Resolve ExceptionTicket
        PayDB->>Bank: Upload PGP Decision File -> /outbound/positive-pay/decisions/
    else Unactioned at 13:45 ET (Cutoff - 15m Fail-Closed Guard)
        Watchdog->>PayDB: Auto-Default Decision = RETURN ("FAIL_CLOSED_CUTOFF_DEFAULT")
        Watchdog->>OpsDB: Audit POSITIVE_PAY_AUTO_RETURNED
        Watchdog->>Bank: Upload PGP Decision File (RETURN) before 14:00 ET Bank Cutoff
    end
```

---

### 3.2 BAI2 Bank Statement Ingestion & Deterministic 3-Way Cash Reconciliation

In the currently built Slice 3 baseline (`[PARTIAL / BASELINE]`), `ReconcileReceiptCommand` performs **2-way operational verification** (`RenewalOrder` approved quote ↔ `PTO Receipt PDF`). While sufficient to confirm the patent office issued a receipt, corporate treasury requires **3-way cash reconciliation** against the bank's authoritative prior-day ledger statement (**ANSI X9.43 BAI2**) to prove actual cash left/entered the bank account at the expected minor-unit amount.

#### A. BAI2 Record Grammar & Fail-Closed Parser Architecture

BAI2 files are comma-delimited, slash-terminated (`/`) ASCII records ingested daily at `06:00 UTC` from `/inbound/bai2/`. All monetary fields in BAI2 are already **integer minor units** (for `USD`, 2 implied decimal places—zero decimal points appear in the file).

| Record Code | Record Name | Key Fields & Fail-Closed Integrity Validation |
| :---: | :--- | :--- |
| **`01`** | **File Header** | `01,SenderId,ReceiverId,FileDate(yyMMdd),FileTime(HHmm),FileId,RecordLength,BlockSize,VersionNumber(2)/` — Rejects file if `(sender_id, file_date, file_id)` or `file_sha256` already exists in `payments.bai2_statement_files`. |
| **`02`** | **Group Header** | `02,UltimateReceiverId,OriginatorAba,GroupStatus(1=Update),AsOfDate(yyMMdd),AsOfTime,Currency(USD),AsOfDateModifier(2=Final)/` |
| **`03`** | **Account Identifier & Summary** | `03,CustomerAccountNumber,Currency,TypeCode,Amount,ItemCount,FundsType,.../` — Captures `010` Opening Ledger, `015` Closing Ledger, `045` Closing Available, `100` Total Credits, `400` Total Debits. Validates `Opening(010) + Credits(100) - Debits(400) == Closing(015)`. |
| **`16`** | **Transaction Detail** | `16,TypeCode(3-digit),AmountMinorUnits,FundsType,BankReference,CustomerReference,Text/` — Each `16` record represents one settled cash credit or debit line. |
| **`88`** | **Continuation** | `88,ContinuationText/` — Appends overflow summary triples (after `03`) or NACHA Addenda / Wire OBI remittance text (after `16`) to the immediately preceding logical record. |
| **`49`** | **Account Trailer** | `49,AccountControlTotalMinorUnits,NumberOfRecords/` — **Fail-Closed Check:** `AccountControlTotal` MUST equal `sum(all 03 summary amounts) + sum(all 16 detail amounts)` and `NumberOfRecords` MUST equal exact physical line count from `03` through `49` (including `88` lines). |
| **`98`** | **Group Trailer** | `98,GroupControlTotalMinorUnits,NumberOfAccounts,NumberOfRecords/` — Must equal `sum(49 totals)` and physical line count from `02` through `98`. |
| **`99`** | **File Trailer** | `99,FileControlTotalMinorUnits,NumberOfGroups,NumberOfRecords/` — Must equal `sum(98 totals)` and total physical lines in file (`01` through `99`). Any trailer mismatch aborts ingestion atomically and opens a `CRITICAL` `BAI2_CORRUPT_CONTROL_TOTAL` ticket. |

#### B. Standard BAI2 Transaction Type Codes Handled by `Bai2StatementParser`

| BAI2 Type Code | Direction | Description | Expected Platform Rail Mapping |
| :---: | :---: | :--- | :--- |
| **`165`** | Credit (`+`) | Preauthorized ACH Credit Received | Inbound Tenant `ACH_API` / `ACH_NACHA_SFTP` collection or card processor daily net payout |
| **`175`** | Credit (`+`) | Merchant Card / Check Deposit Credit | Inbound `CREDIT_CARD_API` settlement batch deposit |
| **`195`** | Credit (`+`) | Incoming Money Transfer (Wire) | Tenant escrow wire funding |
| **`455`** | Debit (`-`) | Preauthorized ACH Debit | Outbound `ACH_API` / `ACH_NACHA_SFTP` (`CCD`/`CTX`) PTO disbursement |
| **`469`** | Debit (`-`) | Miscellaneous ACH Debit | Virtual Card batch settlement sweep or PTO deposit-account pull |
| **`475`** | Debit (`-`) | Check Paid | Physical PTO draft cleared against `PositivePayIssueRecord` |
| **`495`** | Debit (`-`) | Outgoing Money Transfer (Wire) | Foreign IP Agent international wire settlement (`LOCAL_AGENT`) |
| **`555` / `557`** | Debit (`-`) | Deposited / ACH Item Returned | Bank ledger debit reversing a previously credited inbound `R01`/`R29` return |
| **`575`** | Debit (`-`) | Zero-Balance / Controlled Disbursement Debit | Treasury sweep transfer |
| **`699`** | Debit (`-`) | Bank Service Charge / Analysis Fee | Bank account maintenance or per-wire fee (matched to fee rule or Suspense) |

#### C. Concrete Balanced Mock BAI2 Statement Snippet (Exact Control Sums & Record Counts)

- Opening Ledger (`010`): `50000000` (\$500,000.00) + Credits (`100`, 1 item): `225000` (\$2,250.00) - Debits (`400`, 3 items): `352500` (\$3,525.00) = Closing Ledger (`015`): `49872500` (\$498,725.00).
- `03` Summary Sum = `100450000`; `16` Detail Sum = `225000 + 175000 + 176000 + 1500 = 577500`; `49`/`98`/`99` Control Total = `101027500`; Physical Line Counts = `9` (Account), `11` (Group), `13` (File):

```text
01,021000021,IPPLATFORMSVC,261229,0600,BAI20261229A,80,1,2/
02,IPPLATFORMSVC,021000021,1,261228,2359,USD,2/
03,440099887766,USD,010,50000000,,,015,49872500,,,100,225000,1,,400,352500,3,/
16,165,225000,0,BKREF900101,01945f2a8b1c7d3e9f00112233445566:ACH:1,CCD TENANT FUNDING/
88,ORIG CO NAME=ACME ROBOTICS INC INV=REN-20261226-445566778899/
16,455,175000,0,BKREF900102,01945f204c917a119100223344556677:1,CCD USPTO MAINT FEE/
88,PAT=US10987654 WIN=US_MAINT_3_5Y TRACE=021000020000001/
16,495,176000,0,BKREF900103,01945f20778899001122334455667788:1,INTL WIRE TOKYO AGENT/
88,PAT=JP2021554433 QUOTE=175000 CORRESP_BANK_FEE=1000/
16,699,1500,0,BKREF900104,NONEREF,MONTHLY ACCOUNT ANALYSIS CHARGE/
49,101027500,9/
98,101027500,1,11/
99,101027500,1,13/
```

#### D. Deterministic 3-Way Matching Rules, Variance Tolerance & Suspense Routing

`ThreeWayCashReconciliationService` joins three immutable facts in integer minor units:
1. **Leg 1 — Internal Approved Obligation:** `RenewalOrder` + `PaymentInstruction` / `PtoTransaction` (`ApprovedDisbursementMinorUnits`, `IdempotencyKey`, `BatchId`, `ExternalReference`).
2. **Leg 2 — Bank Ledger Cash Line:** `Bai2TransactionLine` (`16` record `AmountMinorUnits`, `TypeCode`, `BankReference`, `CustomerReference`, `88` remittance tokens).
3. **Leg 3 — Official Counterparty Receipt:** `DocumentAttachment` (`PTO_TRANSACTION` Receipt PDF SHA-256 + `ReceiptVerifiedMinorUnits`).

**Deterministic Matching Passes (Executed in Strict Order, Zero Heuristics or Fuzzy ML):**
- **Pass 1 — Exact 1:1 Reference & Minor-Unit Match:** `Leg2.CustomerReference == Leg1.IdempotencyKey` (or `88` `TRACE=` matches `Leg1.NetworkTraceNumber`) **and** `Leg1.AmountMinorUnits == Leg2.AmountMinorUnits == Leg3.ReceiptMinorUnits` -> Marks `CashReconciliationStatus = MATCHED_EXACT_3WAY` (illustrated by `BKREF900102` for `175000` above).
- **Pass 2 — Exact N:1 Batch Settlement Match:** `Leg2.CustomerReference == BatchId` (NACHA Batch Header / Virtual Card `BatchId`) **and** `sum(Leg1_i.AmountMinorUnits for i in Batch) == Leg2.AmountMinorUnits` -> Allocates bank settlement line proportionally across all `N` batch child transactions without rounding loss and marks each child `MATCHED_BATCH_3WAY` once its Leg 3 receipt is present.
- **Pass 3 — Bounded FX / Correspondent Wire Fee Tolerance Match:** Reference matches deterministically (`CustomerReference == IdempotencyKey`), Leg 3 receipt matches Leg 1 principal, and `0 < |Leg2.AmountMinorUnits - Leg1.AmountMinorUnits| <= MaxBankFeeVarianceMinorUnits` (`2_500L` = \$25.00, matching `FeeScheduleCalculator.FeeVarianceToleranceMinorUnits`):
  - Marks `MATCHED_WITH_TOLERANCE_VARIANCE` (illustrated by `BKREF900103`: `176000` bank wire debit vs `175000` order principal = `+1000` minor units / +\$10.00 correspondent fee).
  - **Honest Accounting Rule:** Never silently overwrites `Leg1`; writes an explicit `VarianceJournalLine` (`Category = BANK_WIRE_OR_FX_VARIANCE`, `AmountMinorUnits = +1000`) absorbed by platform treasury overhead (not silently billed to the tenant).
- **Pass 4 — Suspense Account Routing (Unmatched / Out-of-Tolerance / Stale In-Flight):**
  - **Unmatched Bank Line (`Leg 2` without `Leg 1`):** e.g., `BKREF900104` (`699`, `1500` minor units) or an unexpected wire credit -> Creates `SuspenseLedgerEntry` (`SUSPENSE_UNEXPLAINED_DEBIT` or `SUSPENSE_UNAPPLIED_CREDIT`, status `OPEN`) + `HIGH`/`CRITICAL` `ExceptionTicket` (`UNMATCHED_BANK_CASH`).
  - **Out-of-Tolerance Variance (`|Leg2 - Leg1| > 2_500L`):** Holds order in `CASH_VARIANCE_EXCEPTION`, parks full delta in `SuspenseLedgerEntry`, and opens `CRITICAL` `ExceptionTicket` (`CASH_SETTLEMENT_VARIANCE`) requiring `FINANCE_APPROVER` + `PLATFORM_OPS` sign-off.
  - **Stale Unsettled Dispatch (`Leg 1` `DISPATCHED`/`CONFIRMED_PAID` with no `Leg 2` BAI2 line after `T + 3` banking days):** Opens `HIGH` `ExceptionTicket` (`STALE_MISSING_BAI2_SETTLEMENT`).

```mermaid
sequenceDiagram
    autonumber
    participant SFTP as Bank SFTP (/inbound/bai2)
    participant Parser as Bai2IngestionWorker + Bai2StatementParser
    participant PayDB as PaymentsDbContext (bai2_*, suspense_entries)
    participant Engine as ThreeWayCashReconciliationService
    participant OpsDB as OpsAuditDbContext (ops.exception_tickets + audit_entries)

    SFTP-->>Parser: Poll BAI20261229A.bai2.pgp + .sha256
    Parser->>Parser: Decrypt PGP + Verify SHA-256 + Validate 03/16/49/98/99 Control Totals
    alt Control Total Mismatch
        Parser->>OpsDB: Open CRITICAL Ticket (BAI2_CORRUPT_CONTROL_TOTAL) & Abort TX
    else Valid BAI2 File
        Parser->>PayDB: Persist Bai2StatementFile + Bai2TransactionLines (Atomic TX)
        Parser->>Engine: Run 3-Way Match (Leg1 Obligation <-> Leg2 BAI2 16 <-> Leg3 Receipt PDF)
        alt Pass 1 or Pass 2: Exact 1:1 / N:1 Batch Match (BKREF900102 = 175000)
            Engine->>PayDB: Mark MATCHED_EXACT_3WAY + Audit CASH_RECONCILED_3WAY
        else Pass 3: Within 2500 Minor-Unit Tolerance (BKREF900103 = 176000 vs 175000)
            Engine->>PayDB: Book +1000 VarianceJournalLine + Mark MATCHED_WITH_TOLERANCE_VARIANCE
        else Pass 4: Unmatched or Variance > 2500 (BKREF900104 = 1500)
            Engine->>PayDB: Create SuspenseLedgerEntry (SUSPENSE_UNEXPLAINED_DEBIT, 1500)
            Engine->>OpsDB: Open ExceptionTicket (UNMATCHED_BANK_CASH) + Audit SUSPENSE_ENTRY_CREATED
        end
    end
```

---

## 4. Gap Analysis & Phased Implementation Plan

### 4.1 Repository Audit Matrix (Current Codebase vs. Sections 1–3)

| Capability Area | LLD Ref | Current Status | What Exists in Repo Today (`Slices 0–3`) | Gap to Close (`Slices 4–8`) |
| :--- | :---: | :---: | :--- | :--- |
| **Core Modular Monolith, 4 Schemas, Money VO, Fail-Closed Tenant Isolation & Immutable Audit Trigger** | §1.1–1.4 | **`[IMPLEMENTED]`** | 21 `.NET 11` projects, `Money` (`long`), 16 PostgreSQL tables across `tenancy`/`docketing`/`payments`/`ops`, `AuditSaveChangesInterceptor`, `trg_audit_entries_immutable`, 30 `NetArchTest` rules. | Minor: wire `TenancyDbContext.OutboxMessages` into `OutboxRelayWorker` and add conditional `UsingAzureServiceBus` branch in `Program.cs` (`Slice 4`). |
| **Deterministic Docketing, Azurite/Blob PDF Storage (SHA-256) & Dual-Approval PTO State Machine** | §1.3, §1.5 | **`[IMPLEMENTED]`** | `IpAsset`, `DocketEvent`, `DocumentAttachment`, `RenewalOrder`, `PtoTransaction`, `RenewalInvoice`, 3 Mock PTO adapters (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`), Angular 22 SPA (`/onboarding`, `/portfolio`, `/renewals`, `/ops`). | Complete E2E Day-in-the-Life test project (`tests/E2E/`) already planned in `docs/plans/slice-04-e2e-cicd-and-aks.md` (`Slice 4`). |
| **Credit Card REST API (Tokenized Vault, Auth/Capture, `Idempotency-Key`, HMAC-SHA256 Webhooks, Declines/Timeouts/Chargebacks)** | §2.1, §2.5 | **`[PARTIAL / BASELINE]`** | Only `PaymentMethodSummary` (`Brand`, `Last4`, `ExternalToken`) stored on `tenancy.subscriptions`; invoices stay `ISSUED` with zero card gateway calls or webhook endpoints. | **`[PLANNED / GAP]` -> `Slice 5`**: `TenantPaymentInstrument`, `PaymentInstruction`, `MockCardPaymentRailAdapter`, Auth/Capture/Void commands, HMAC webhook endpoint & deduplication inbox. |
| **ACH REST API (Micro-Deposit/Instant Verification, `CCD`/`CTX` SEC Codes, T+1/T+2 Settlement, `R01`/`R02`/`R29` & NOCs)** | §2.3, §2.5 | **`[PLANNED / GAP]`** | Zero bank account verification, SEC code modeling, or ACH return/NOC handling exists in the repo. | **`[PLANNED / GAP]` -> `Slice 5`**: Bank token + micro-deposit verification lockout, `MockAchApiRailAdapter`, async settlement + `R01`/`R02`/`R29`/NOC webhook transitions. |
| **Credit Card File Transfer (Commercial Virtual Card Batch SFTP + PGP + Settlement Reconciliation)** | §2.2, §2.5 | **`[PLANNED / GAP]`** | Zero Virtual Card batch generator, PGP service, or settlement file poller exists. | **`[PLANNED / GAP]` -> `Slice 6`**: `VirtualCardBatchFileGenerator`, `PgpCryptoService` (Key Vault / dev keyring), atomic SFTP `.pgp` + `.sha256` drop, inbound settlement poller. |
| **ACH SFTP File Transfer (94-Char Fixed-Width NACHA `CCD`/`CTX`, Entry Hash, Block-10 Padding, PGP, 2-Stage Ack/Return Files)** | §2.4, §2.5 | **`[PARTIAL / BASELINE]`** | `MockBulkPtoAdapter` uploads a plain unencrypted 8-column CSV to `atmoz/sftp:/upload/pto_batch_{id}.csv`. | **`[PLANNED / GAP]` -> `Slice 6`**: Strict 94-byte `NachaFileGenerator` (`1`/`5`/`6`/`7`/`8`/`9` + `9999...` block padding), PGP + `.sha256`, Stage-1 functional ack & Stage-2 `99` return file ingestion. |
| **Positive Pay (Outbound Check/ACH Issue File + Inbound Exception Polling + Pre-Cutoff Fail-Closed `RETURN` Workflow)** | §3.1 | **`[PLANNED / GAP]`** | Zero Positive Pay aggregates, SFTP directories, cutoff watchdog, or `/ops` Pay/Return decision UI exists. | **`[PLANNED / GAP]` -> `Slice 7`**: `PositivePayIssueRecord`, `PositivePayException`, outbound issue generator, inbound exception poller, `T-15m` auto-`RETURN` watchdog, `/ops` cutoff UI. |
| **BAI2 Bank Statement Parser, True 3-Way Cash Reconciliation, Variance Journal & Suspense Account Routing** | §3.2 | **`[PARTIAL / BASELINE]`** | `ReconcileReceiptCommand` performs **2-way** matching (`RenewalOrder` quote ↔ PTO Receipt PDF) with `2_500L` fee tolerance, without bank statement verification or Suspense ledger entries. | **`[PLANNED / GAP]` -> `Slice 8`**: Full BAI2 (`01`/`02`/`03`/`16`/`88`/`49`/`98`/`99`) parser, `ThreeWayCashReconciliationService`, `VarianceJournalLine`, `SuspenseLedgerEntry`, and `/ops` Cash & Suspense workbench. |

> [!TIP]
> **Prerequisite Note on `Slice 4`:** `docs/plans/slice-04-e2e-cicd-and-aks.md` already plans End-to-End Acceptance Hardening, CI/CD, MassTransit `AzureServiceBus` config switching in `Program.cs`, and `TenancyDbContext.OutboxMessages` relay. The four new vertical slices below (**Slices 5–8**) layer directly on top of Slices 0–4 using `.agents/skills/01-planner/references/task-template.md`.

---

### 4.2 Vertical-Slice Implementation Plans (`Slices 5–8`)

---

#### Plan A — Slice 5: Credit Card & ACH REST API Rails, Tokenized Vault & HMAC Webhooks

##### Slice ID & BRD Mapping
- **Slice**: `Slice 5: Tokenized Credit Card & Corporate ACH REST API Rails with HMAC-SHA256 Webhook Reconciliation`
- **BRD IDs**: `BR-01, BR-04, BR-05, BR-07, BR-08`

##### 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/TenantPaymentInstrument.cs`: Manages tokenized `CARD` (`pm_cc_*`) and `BANK_ACH` (`ba_tok_*`) instruments; tracks verification lifecycle (`UNVERIFIED` -> `MICRO_DEPOSITS_SENT` -> `VERIFIED` -> `VERIFICATION_LOCKED` | `DEBIT_FILTER_BLOCKED` | `INVALIDATED`) with 3-strike micro-deposit lockout.
  - `Aggregates/PaymentInstruction.cs` + `Entities/PaymentRailAttempt.cs`: Tracks inbound invoice collection and outbound API disbursements across states `CREATED` -> `AUTHORIZING` -> `AUTHORIZED` -> `CAPTURING` -> `CAPTURED` (Card) and `QUEUED` -> `ACCEPTED_BY_ODFI` -> `SETTLED_PROVISIONAL` -> `FINALIZED` | `RETURNED` (ACH), plus `AWAITING_GATEWAY_CONFIRMATION` and `DISPUTED`.
- **Value Objects** (`ValueObjects/`):
  - `AbaRoutingSummary.cs` (validates 9-digit ABA mod-10 checksum during tokenization, stores only masked `****1234` + bank name), `AchSecCode.cs` (enforces B2B `CCD` or `CTX` only—rejects consumer `PPD`/`WEB`), `AchReturnReason.cs` (`R01`, `R02`, `R03`, `R04`, `R10`, `R29`, and NOC `C01`–`C03`).
- **Invariants / Rules Enforced**:
  - Zero raw PAN/CVV/full bank account numbers accepted (Luhn/13–19-digit PAN guard throws `DomainException("RAW_PAN_FORBIDDEN", 400)`).
  - Golden Rules #1–#5: No capture/debit without `APPROVED` order or issued invoice; `202 Accepted` never marks `FINALIZED`/`CONFIRMED_PAID`; HTTP timeouts enter `AWAITING_GATEWAY_CONFIRMATION` with zero auto-retry; `R29` blocks re-origination immediately; `R01` permits at most 2 controlled retries.

##### 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Application/`):
  - `Commands/RegisterPaymentInstrument/RegisterPaymentInstrumentCommand.cs`
  - `Commands/VerifyMicroDeposits/VerifyMicroDepositsCommand.cs`
  - `Commands/AuthorizeCardPayment/AuthorizeCardPaymentCommand.cs`
  - `Commands/CaptureCardPayment/CaptureCardPaymentCommand.cs`
  - `Commands/InitiateAchTransfer/InitiateAchTransferCommand.cs`
  - `Commands/ProcessPaymentWebhook/ProcessPaymentWebhookCommand.cs` (handles `payment_intent.captured`, `charge.dispute.created`, `ach.transfer.settled`, `ach.transfer.returned`, `ach.transfer.noc`)
  - `Commands/InquirePaymentRailStatus/InquirePaymentRailStatusCommand.cs`
  - `Queries/ListPaymentInstruments/ListPaymentInstrumentsQuery.cs` & `Queries/ListPaymentInstructions/ListPaymentInstructionsQuery.cs`
- **Port Interfaces** (`Ports/IPaymentRailPorts.cs`):
  - `IPaymentRailAdapter`, `IPaymentRailResolver`, `IWebhookSignatureVerifier`, `ITenantPaymentInstrumentRepository`, `IPaymentInstructionRepository`, `IInboundWebhookInboxStore`.

##### 3. Infrastructure & API
- **EF Core 11 Migration / Schema** (`PaymentsDbContext` migration `AddCardAndAchApiRails` in `payments` schema):
  - `payments.tenant_payment_instruments` (`id`, `tenant_id`, `instrument_type`, `external_token`, `brand_or_bank`, `last4`, `routing_last4`, `exp_month`, `exp_year`, `verification_status`, `failed_verify_attempts`, `micro_deposit_a_minor`, `micro_deposit_b_minor`, `is_default`, `created_at_utc`; check `ck_instruments_no_pan_length` on `last4 char(4)`).
  - `payments.payment_instructions` (`id`, `tenant_id`, `renewal_order_id`, `invoice_id`, `instrument_id`, `rail`, `direction`, `sec_code`, `amount_minor_units`, `currency`, `status`, `attempt_count`, `external_transaction_id`, `auth_expires_at_utc`, `return_or_decline_code`, `created_at_utc`, `updated_at_utc`).
  - `payments.payment_rail_attempts` (`id`, `tenant_id`, `payment_instruction_id`, `idempotency_key`, `phase`, `attempt_number`, `outcome`, `processor_fee_minor_units`, `network_reference`, `occurred_at_utc`; unique `ux_rail_attempts_tenant_idempotency`).
  - `payments.inbound_webhook_events` (`id`, `provider`, `provider_event_id`, `event_type`, `payload_sha256`, `payload_json`, `received_at_utc`; unique `ux_inbound_webhooks_provider_event`).
- **Adapters & MassTransit Messages / Outbox**:
  - `RailAdapters/MockCardPaymentRailAdapter.cs` (`SUCCESS`, `SOFT_DECLINE`, `HARD_DECLINE`, `TIMEOUT`, `CHARGEBACK`), `RailAdapters/MockAchApiRailAdapter.cs` (`SUCCESS_T1`, `TIMEOUT`, `RETURN_R01`, `RETURN_R02`, `RETURN_R29`, `NOC_C01`), `Security/HmacSha256WebhookVerifier.cs` (`CryptographicOperations.FixedTimeEquals` + 300s replay check).
  - Integration events in `BuildingBlocks.Application`: `CheckPaymentRailStatusIntegrationEvent`, `InvoiceFundedIntegrationEvent` (consumed by `Tenancy` / `Payments` to mark `SoftwareInvoice` / `RenewalInvoice` `PAID`).
- **REST Endpoints** (`backend/src/Host.Api/Endpoints/PaymentRailEndpoints.cs`):
  - `POST /api/v1/payment-instruments` & `GET /api/v1/payment-instruments`
  - `POST /api/v1/payment-instruments/{id:guid}/verify-microdeposits`
  - `POST /api/v1/payments/instructions` & `GET /api/v1/payments/instructions`
  - `POST /api/v1/webhooks/payments/{provider}` (raw-body HMAC-SHA256 verified ingress)
  - `POST /api/v1/mocks/rails/{rail}/mode` (`PLATFORM_OPS` / `SYSTEM` chaos toggle)
- **`NetArchTest` Additions** (`backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs`):
  - Assert no Domain/Application DTO or entity property name contains `CardNumber`, `Pan`, `Cvv`, `Cvc`, or `RawAccountNumber`; assert `Payments.Application` has zero dependency on `System.Security.Cryptography.Xml` or HTTP client packages.

##### 4. Angular 22 UI
- **Feature Route & Components**:
  - Update `frontend/src/app/features/renewals/renewals-page.component.ts`: Add **Payment Instruments & Funding Status** panel (Signal Form to register tokenized Card or ACH `CCD` bank token, complete 2-amount micro-deposit verification, and view Auth/Capture vs. ACH `SETTLED_PROVISIONAL` badges).
  - Update `frontend/src/app/features/ops/ops-page.component.ts`: Add Card/ACH rail failure-mode toggles (`SOFT_DECLINE`, `CHARGEBACK`, `RETURN_R01`, `RETURN_R29`) and R-code / chargeback evidence resolution actions.
- **Role Access**: `COMPANY_ADMIN` & `FINANCE_APPROVER` (manage payment instruments & initiate funding); `PLATFORM_OPS` (rail exception triage & mock rail mode switcher).

##### 5. Verification & Exit Gate
- **Unit Tests** (`IpPlatform.Payments.UnitTests`):
  - ABA mod-10 routing validation, consumer SEC code (`PPD`/`WEB`) rejection, 3-strike micro-deposit lockout, Card Auth->Capture->Dispute transitions, `R01` max-2-retry cap, `R29` zero-retry debit-filter block, HMAC-SHA256 valid/expired-timestamp/tampered-body verification.
- **Integration / Mock Rail Failure Tests** (`IpPlatform.IntegrationTests/SliceFivePaymentRailTests.cs`):
  - Full Card Auth + Capture + HMAC webhook marks `RenewalInvoice` `PAID`; duplicate webhook `provider_event_id` is idempotent; Card `TIMEOUT` triggers read-only status inquiry without double-charging; ACH `R29` webhook opens `CRITICAL` `ExceptionTicket` and blocks re-initiation; cross-tenant instrument access returns `404`.
- **Manual Acceptance Check**:
  - Register an ACH `CCD` instrument in `/renewals`, verify micro-deposits (`32` & `45` cents), fund a renewal, flip `ACH_API` to `RETURN_R29` in `/ops`, trigger webhook simulation, and confirm `CRITICAL` ticket + `ops.audit_entries` trail.

---

#### Plan B — Slice 6: NACHA (`CCD`/`CTX`) & Virtual Card Batch SFTP Disbursements with PGP Encryption

##### Slice ID & BRD Mapping
- **Slice**: `Slice 6: 94-Char NACHA (CCD/CTX) & Commercial Virtual Card Batch SFTP Disbursements with PGP & SHA-256`
- **BRD IDs**: `BR-04, BR-05, BR-07`

##### 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/DisbursementBatch.cs` + `Entities/DisbursementBatchItem.cs`: Models `NACHA_ACH` and `VIRTUAL_CARD` file batches (`ASSEMBLING` -> `GENERATED` -> `UPLOADED_AWAITING_ACK` -> `ACCEPTED_BY_BANK` -> `PARTIALLY_SETTLED` | `SETTLED` | `REJECTED_SYNTAX`).
- **Value Objects**:
  - `NachaTraceNumber.cs` (`{8-digit ODFI}{7-digit sequence}`), `NachaEntryHash.cs` (computes rightmost 10 digits of summed 8-digit RDFI routing prefixes in `checked` `long` arithmetic), `FileIdModifier.cs` (`A`–`Z`, `0`–`9`).
- **Invariants / Rules Enforced**:
  - Every generated NACHA line is verified `Length == 94` ASCII characters and `TotalLines % 10 == 0` before encryption.
  - Batch control total (`long` minor units) must equal exact sum of `APPROVED` child obligations; missing SFTP ack past 45 minutes never triggers automatic file re-upload (**Golden Rule #3**).

##### 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/GenerateAndUploadNachaBatch/GenerateAndUploadNachaBatchCommand.cs`
  - `Commands/GenerateAndUploadVirtualCardBatch/GenerateAndUploadVirtualCardBatchCommand.cs`
  - `Commands/IngestBankFunctionalAck/IngestBankFunctionalAckCommand.cs`
  - `Commands/IngestNachaReturnFile/IngestNachaReturnFileCommand.cs`
  - `Commands/IngestVirtualCardSettlementFile/IngestVirtualCardSettlementFileCommand.cs`
  - `Queries/ListDisbursementBatches/ListDisbursementBatchesQuery.cs`
- **Port Interfaces**:
  - `IBatchFileGenerator<NachaEntryInstruction>`, `IBatchFileGenerator<VirtualCardBatchInstruction>`, `IPgpCryptoService`, `IBankSftpTransport`, `IDisbursementBatchRepository`.

##### 3. Infrastructure & API
- **EF Core 11 Migration / Schema** (`AddNachaAndVirtualCardBatches` in `payments` schema):
  - `payments.disbursement_batches` (`id`, `tenant_id`, `batch_number`, `rail`, `sec_code`, `file_date`, `file_id_modifier`, `encrypted_file_name`, `plaintext_sha256`, `ciphertext_sha256`, `record_count`, `entry_hash`, `total_debit_minor_units`, `total_credit_minor_units`, `currency`, `status`, `uploaded_at_utc`, `acked_at_utc`; unique `ux_disbursement_batches_date_modifier` on `(rail, file_date, file_id_modifier)`).
  - `payments.disbursement_batch_items` (`id`, `tenant_id`, `batch_id`, `payment_instruction_id`, `renewal_order_id`, `idempotency_key`, `trace_number`, `sequence_number`, `amount_minor_units`, `status`, `return_code`).
- **Adapters, Docker Compose SFTP Mocks & Workers**:
  - `BatchGenerators/NachaFileGenerator.cs` (pure 94-char `1`/`5`/`6`/`7`/`8`/`9` builder + `CTX` multi-addenda support), `BatchGenerators/VirtualCardBatchFileGenerator.cs`, `Security/PgpCryptoService.cs` (`BouncyCastle.Cryptography` + `Azure.Security.KeyVault.Secrets` on AKS / deterministic ephemeral PGP keypair in local dev & Testcontainers), `Sftp/SshNetBankSftpTransport.cs` (atomic `.part` upload -> `RenameFile` + `.sha256` sidecar).
  - Update `infra/docker-compose.yml` `ip-platform-sftp` directory list to provision: `upload,outbound/nacha,outbound/vcard,outbound/positive-pay,inbound/nacha/ack,inbound/nacha/returns,inbound/vcard/settlement,inbound/positive-pay/exceptions,inbound/bai2,archive`.
  - Background poller `BankSftpAckAndSettlementWorker` in `Host.Api/Workers/`.
- **REST Endpoints**:
  - `POST /api/v1/payments/batches/nacha/dispatch` & `POST /api/v1/payments/batches/virtual-card/dispatch`
  - `GET /api/v1/payments/batches`
  - `POST /api/v1/mocks/bank-sftp/simulate-inbound` (drops deterministic PGP-signed `ACK`, `NAK`, NACHA `99` return, or Virtual Card settlement files into `atmoz/sftp` for local testing).
- **`NetArchTest` Additions**:
  - Assert `BouncyCastle` and `Azure.Security.KeyVault` are referenced **only** in `Payments.Infrastructure` (never `Domain` or `Application`).

##### 4. Angular 22 UI
- **Feature Route & Components**:
  - Extend `frontend/src/app/features/ops/ops-page.component.ts` with a **Treasury SFTP Batches** tab listing NACHA (`CCD`/`CTX`) and Virtual Card batches, 10-digit Entry Hash, PGP fingerprint, SHA-256 digest, and one-click buttons to dispatch a batch or simulate inbound bank `ACK` / `R01` return files.
- **Role Access**: `PLATFORM_OPS`, `FINANCE_APPROVER`.

##### 5. Verification & Exit Gate
- **Unit Tests**:
  - Every generated NACHA record (`1`, `5`, `6`, `7`, `8`, `9`, and padding `9`s) is strictly 94 bytes; line count is divisible by 10; `8` & `9` Entry Hash wraps properly past 10 digits; `CTX` emits multi-line `705` addenda and 4-digit addenda count in Record `6` cols `55-58`; PGP encrypt->decrypt round-trip verifies signature and rejects tampered ciphertext.
- **Integration / SFTP Tests** (`SliceSixSftpBatchIntegrationTests.cs` with `atmoz/sftp` Testcontainer):
  - Dispatch 3 `APPROVED` orders into a PGP-encrypted NACHA batch -> verify `.ach.pgp` + `.ach.pgp.sha256` exist in SFTP `/outbound/nacha` and plaintext bytes do NOT appear in ciphertext -> drop PGP-signed inbound `99` return (`R02`) for item #2 -> verify item #1 & #3 progress while item #2 transitions to `RETURNED` and opens an isolated `ExceptionTicket`.
- **Manual Acceptance Check**:
  - Cut a NACHA `CCD` batch from `/ops`, inspect `/outbound/nacha/*.ach.pgp` inside `ip-platform-sftp`, simulate a bank `ACK`, and verify status transitions to `ACCEPTED_BY_BANK`.

---

#### Plan C — Slice 7: Positive Pay Outbound Authorization & Inbound Exception Cutoff Workflow

##### Slice ID & BRD Mapping
- **Slice**: `Slice 7: Check & ACH Positive Pay Issue Transmission, Inbound Exception Polling & Pre-Cutoff Fail-Closed Return`
- **BRD IDs**: `BR-04, BR-07`

##### 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/PositivePayIssueRecord.cs`: Tracks authorized `CHECK` drafts (`CheckSerialNumber`, `CanonicalPayeeName`, `ExactAmount`) and `ACH_DEBIT_RULE` allowlist entries (`OriginatingCompanyId`, `MaxSingleDebit`) across `STAGED` -> `TRANSMITTED` -> `MATCHED_PAID` | `VOIDED`.
  - `Aggregates/PositivePayException.cs`: Tracks bank-reported exception items (`PENDING_DECISION` -> `DECIDED_PAY` | `DECIDED_RETURN` | `AUTO_RETURNED_AT_CUTOFF`), enforcing dual-control separation of duties (`DecidedByActorId != CreatedByActorId` on `PAY` overrides) and cutoff-expired rejection.
- **Value Objects**:
  - `BankCutoffWindow.cs` (`CutoffAtUtc`, `AutoDefaultReturnAtUtc = CutoffAtUtc - 15m`, `IsPastAutoDefault(DateTimeOffset nowUtc)`).
- **Invariants / Rules Enforced**:
  - `DecidePay` throws `DomainException("FORBIDDEN_ROLE", 403)` unless caller is `FINANCE_APPROVER` and `nowUtc < CutoffAtUtc`.
  - Unactioned items at `CutoffAtUtc - 15m` fail closed to `AUTO_RETURNED_AT_CUTOFF` (**Golden Rule #1 — No Silent Payments**).

##### 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/TransmitPositivePayIssueBatch/TransmitPositivePayIssueBatchCommand.cs`
  - `Commands/IngestPositivePayExceptions/IngestPositivePayExceptionsCommand.cs`
  - `Commands/DecidePositivePayException/DecidePositivePayExceptionCommand.cs`
  - `Commands/EnforcePositivePayCutoffDefaults/EnforcePositivePayCutoffDefaultsCommand.cs`
  - `Queries/ListPositivePayExceptions/ListPositivePayExceptionsQuery.cs`
- **Port Interfaces**:
  - `IPositivePayIssueRepository`, `IPositivePayExceptionRepository`, `IBatchFileGenerator<PositivePayIssueInstruction>`, `IBatchFileGenerator<PositivePayDecisionInstruction>`.

##### 3. Infrastructure & API
- **EF Core 11 Migration / Schema** (`AddPositivePayControls` in `payments` schema):
  - `payments.positive_pay_issues` (`id`, `tenant_id`, `renewal_order_id`, `instrument_kind`, `bank_account_masked`, `serial_or_company_id`, `payee_or_originator_name`, `authorized_amount_minor_units`, `currency`, `status`, `transmitted_batch_file`, `issued_at_utc`; unique `ux_positive_pay_issues_serial`).
  - `payments.positive_pay_exceptions` (`id`, `tenant_id`, `positive_pay_issue_id`, `exception_ticket_id`, `bank_item_reference`, `instrument_kind`, `presented_serial_or_company_id`, `presented_payee_name`, `presented_amount_minor_units`, `currency`, `mismatch_reason`, `cutoff_at_utc`, `status`, `decision`, `decided_by_actor_id`, `decision_notes`, `decided_at_utc`; unique `ux_positive_pay_exceptions_bank_ref`).
- **Workers & REST Endpoints**:
  - `PositivePayExceptionIngestionWorker` & `PositivePayCutoffWatchdogWorker` (`TimeProvider`-injected for deterministic testing).
  - `POST /api/v1/payments/positive-pay/issues/transmit`
  - `GET /api/v1/ops/positive-pay/exceptions`
  - `POST /api/v1/ops/positive-pay/exceptions/{id:guid}/decide` (`{ "decision": "PAY" | "RETURN", "notes": "..." }`)

##### 4. Angular 22 UI
- **Feature Route & Components**:
  - Add **Positive Pay Cutoff Queue** banner & table in `frontend/src/app/features/ops/ops-page.component.ts` displaying live countdown to bank cutoff (`cutoffAtUtc`), side-by-side comparison of **Issued vs. Presented** (`Amount`, `Payee`, `Serial / ACH Company ID`), and role-gated `Return Item` (`PLATFORM_OPS`/`FINANCE_APPROVER`) vs. `Approve Pay Override` (`FINANCE_APPROVER` only) actions.
- **Role Access**: `PLATFORM_OPS` (`RETURN` only), `FINANCE_APPROVER` (`PAY` or `RETURN`).

##### 5. Verification & Exit Gate
- **Unit Tests**:
  - `PLATFORM_OPS` attempting `DecidePay` throws `403`; same-actor creator attempting `DecidePay` throws `409 SEPARATION_OF_DUTIES_VIOLATION`; `FakeTimeProvider` advancing to `CutoffAtUtc - 14m` triggers `AUTO_RETURNED_AT_CUTOFF`.
- **Integration Tests** (`SliceSevenPositivePayTests.cs`):
  - Transmit PGP Positive Pay issue file -> drop inbound bank exception file with altered payee & amount + rogue ACH Company ID -> verify `CRITICAL` `ops.exception_tickets` created -> decide `RETURN` on rogue ACH and advance clock past cutoff on unactioned check -> verify PGP decision file uploaded to `/outbound/positive-pay/decisions/` and immutable `ops.audit_entries` written.
- **Manual Acceptance Check**:
  - Simulate an inbound `UNAUTHORIZED_ACH_COMPANY_ID` Positive Pay exception in `/ops`, verify `PLATFORM_OPS` sees `Approve Pay` disabled while `Return Item` is active, switch to `FINANCE_APPROVER`, submit decision, and verify SFTP decision file output.

---

#### Plan D — Slice 8: BAI2 Bank Statement Parser, True 3-Way Cash Reconciliation & Suspense Ledger

##### Slice ID & BRD Mapping
- **Slice**: `Slice 8: ANSI X9 BAI2 Statement Ingestion, Deterministic 3-Way Cash Reconciliation & Suspense Ledger`
- **BRD IDs**: `BR-06, BR-07, BR-08`

##### 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/Bai2StatementFile.cs` + `Entities/Bai2AccountSummary.cs` + `Entities/Bai2TransactionLine.cs`: Models parsed `01`/`02`/`03`/`16`/`88`/`49`/`98`/`99` records and enforces trailer balance invariants.
  - `Aggregates/CashReconciliationMatch.cs` + `Entities/VarianceJournalLine.cs`: Records immutable 3-way linkage (`Leg1: RenewalOrder/PaymentInstruction` + `Leg2: Bai2TransactionLine` + `Leg3: ReceiptDocumentId`) across `MATCHED_EXACT_3WAY`, `MATCHED_BATCH_3WAY`, and `MATCHED_WITH_TOLERANCE_VARIANCE`.
  - `Aggregates/SuspenseLedgerEntry.cs`: Tracks `SUSPENSE_UNAPPLIED_CREDIT`, `SUSPENSE_UNEXPLAINED_DEBIT`, and `SUSPENSE_VARIANCE_HOLD` items from `OPEN` -> `ALLOCATED` | `WRITTEN_OFF`.
- **Domain Services**:
  - `Services/ThreeWayCashReconciliationEngine.cs`: Pure deterministic 4-pass matcher (Pass 1 Exact 1:1 `IdempotencyKey`, Pass 2 N:1 `BatchId`, Pass 3 `<= 2_500L` tolerance variance journal, Pass 4 Suspense routing).
- **Invariants / Rules Enforced**:
  - Any `03` (`010 + 100 - 400 != 015`), `49`, `98`, or `99` control-total or record-count discrepancy throws `DomainException("BAI2_CONTROL_TOTAL_MISMATCH", 422)` and rejects the entire file.
  - A `RenewalOrder` cannot transition to treasury-final `CASH_RECONCILED` unless all three legs (`Approved Obligation`, `BAI2 16 Bank Line`, and `Stored Receipt PDF`) are present and balanced (with any `<= 2_500L` fee delta explicitly booked to `VarianceJournalLine`).

##### 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/IngestBai2Statement/IngestBai2StatementCommand.cs`
  - `Commands/RunThreeWayCashReconciliation/RunThreeWayCashReconciliationCommand.cs`
  - `Commands/DetectStaleUnsettledDispatches/DetectStaleUnsettledDispatchesCommand.cs`
  - `Commands/ResolveSuspenseEntry/ResolveSuspenseEntryCommand.cs`
  - `Queries/GetCashReconciliationSummary/GetCashReconciliationSummaryQuery.cs` & `Queries/ListSuspenseEntries/ListSuspenseEntriesQuery.cs`
- **Port Interfaces**:
  - `IBai2StatementParser`, `IBai2StatementRepository`, `ICashReconciliationRepository`, `ISuspenseLedgerRepository`.

##### 3. Infrastructure & API
- **EF Core 11 Migration / Schema** (`AddBai2AndThreeWayReconciliation` in `payments` schema):
  - `payments.bai2_statement_files` (`id`, `sender_id`, `receiver_id`, `file_id`, `as_of_date`, `file_sha256`, `file_control_total_minor_units`, `record_count`, `ingested_at_utc`; unique `ux_bai2_files_sha256` and `ux_bai2_files_sender_file_id`).
  - `payments.bai2_transaction_lines` (`id`, `statement_file_id`, `tenant_id`, `account_number_masked`, `type_code`, `direction`, `amount_minor_units`, `currency`, `bank_reference`, `customer_reference`, `remittance_text`, `match_status`; unique `ux_bai2_lines_file_bank_ref`).
  - `payments.cash_reconciliation_matches` (`id`, `tenant_id`, `renewal_order_id`, `payment_instruction_id`, `bai2_line_id`, `receipt_document_id`, `match_mode`, `obligation_minor_units`, `bank_settled_minor_units`, `variance_minor_units`, `reconciled_at_utc`).
  - `payments.suspense_ledger_entries` (`id`, `tenant_id`, `bai2_line_id`, `exception_ticket_id`, `suspense_type`, `amount_minor_units`, `currency`, `status`, `resolution_notes`, `resolved_by_actor_id`, `created_at_utc`, `resolved_at_utc`).
  - Add `cash_reconciliation_status` (`UNRECONCILED`, `RECEIPT_VERIFIED_AWAITING_BAI2`, `CASH_RECONCILED`, `CASH_VARIANCE_EXCEPTION`) column to `payments.renewal_orders`.
- **Parser, Workers & REST Endpoints**:
  - `Bai2/AnsiBai2StatementParser.cs` (streaming line state machine handling `88` continuations across both `03` and `16` records), `Workers/Bai2IngestionAndReconciliationWorker.cs`.
  - `POST /api/v1/ops/reconciliation/bai2/ingest` (manual upload or trigger SFTP `/inbound/bai2` poll)
  - `GET /api/v1/ops/reconciliation/summary`
  - `GET /api/v1/ops/reconciliation/suspense` & `POST /api/v1/ops/reconciliation/suspense/{id:guid}/resolve`

##### 4. Angular 22 UI
- **Feature Route & Components**:
  - Update `frontend/src/app/features/renewals/renewals-page.component.ts`: Show 3-leg verification indicator (`1. Finance Approved` -> `2. PTO Receipt PDF` -> `3. BAI2 Bank Cash Settled`) on each renewal row.
  - Extend `frontend/src/app/features/ops/ops-page.component.ts`: Add **BAI2 Cash Reconciliation & Suspense Ledger** tab showing ingested statement control totals, 3-way matched items, tolerance variances (`MoneyPipe`), and interactive Suspense Entry allocation/resolution Signal Form.
- **Role Access**: `PLATFORM_OPS` & `FINANCE_APPROVER`.

##### 5. Verification & Exit Gate
- **Unit Tests**:
  - `AnsiBai2StatementParserTests`: parses multi-line `88` continuations on `03` and `16`; rejects tampered `49`, `98`, or `99` control totals or record counts; rejects `010 + 100 - 400 != 015` ledger imbalance.
  - `ThreeWayCashReconciliationEngineTests`: verifies Pass 1 (`175000 == 175000`), Pass 2 (3-item NACHA batch sum), Pass 3 (`176000` vs `175000` books `+1000` `VarianceJournalLine`), and Pass 4 (`699` `1500` fee + `> 2_500L` variance route to `SuspenseLedgerEntry`).
- **Integration Tests** (`SliceEightBai2ReconciliationTests.cs`):
  - Execute full renewal through PTO receipt (`RECEIPT_VERIFIED_AWAITING_BAI2`) -> drop PGP-encrypted 13-line sample BAI2 statement into `atmoz/sftp:/inbound/bai2` -> run worker -> verify exact match upgrades order to `CASH_RECONCILED`, `+1000` wire fee books `VarianceJournalLine`, unmatched `1500` `699` line opens `SuspenseLedgerEntry` + `ops.exception_tickets`, and duplicate BAI2 re-upload is rejected idempotently.
- **Manual Acceptance Check**:
  - Upload/trigger the sample BAI2 file from `/ops`, inspect the 3-way match badge on `/renewals`, and allocate the \$15.00 (`1500` minor units) bank analysis charge from the Suspense Ledger with full `ops.audit_entries` verification.
