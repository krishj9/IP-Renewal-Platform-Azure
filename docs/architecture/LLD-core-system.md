# Low-Level Design (LLD): Core Modular Monolith (As-Built — Slices 0–3 & 5–8)

> [!NOTE]
> **Reference Architecture Disclaimer:** This repository and documentation describe a **non-commercial educational and reference architecture prototype** modeled on the IP & trademark renewal domain. All Patent & Trademark Office (PTO) integrations, payment processor tokens, SFTP bank feeds, NACHA batches, Positive Pay files, and BAI2 statements are simulated for engineering demonstration. Nothing in this repository is a commercial SaaS product or competitor to businesses operating in the IP management or treasury domains.

> [!TIP]
> **Visual HTML Edition:** An interactive, self-contained HTML variation of this document with 7 static SVG architecture diagrams and filterable table/API catalogs is available at [LLD-core-system.html](LLD-core-system.html).

---

## Document Scope

This document is the **As-Built Low-Level Design (LLD)** for the implemented `.NET 11` + `Angular 22` Modular Monolith (`Slices 0–3` and `Slices 5–8`), covering `BR-01` through `BR-09`, tokenized Credit Card & Corporate ACH REST rails, 94-byte NACHA & Virtual Card PGP SFTP batches, Positive Pay dual-control cutoff enforcement, and ANSI X9 BAI2 3-way cash reconciliation — verified by **137 automated tests** (`128` backend across `5` projects + `9` Angular Vitest tests) and **44 `NetArchTest` fitness rules**.

- **Payment Rails & Bank Reconciliation Specification:** [SPEC-payment-rails-and-reconciliation.md](SPEC-payment-rails-and-reconciliation.md)
- **Vertical-Slice Delivery Plans:** `docs/plans/slice-00-foundation.md` through `docs/plans/slice-08-bai2-three-way-reconciliation.md`
- **Operational Guides:** [01 Quickstart](../guides/01-developer-quickstart.md) · [02 API Cookbook](../guides/02-api-and-domain-cookbook.md) · [03 Azure/AKS Runbook](../guides/03-azure-aks-deployment-runbook.md) · [04 Local Minikube](../guides/04-local-kubernetes-minikube.md)

### Non-Negotiable Architectural & Financial Invariants (Enforced Across All Sections)

1. **Tenant Isolation (`tenant_id` Everywhere):** Every tenant-owned table includes `tenant_id uuid NOT NULL`, every repository query filters explicitly by `tenant_id`, and every EF Core `DbContext` enforces fail-closed global query filters (`_requestContext.TenantId.HasValue && e.TenantId == _requestContext.TenantId.Value`).
2. **Integer Minor Units Only (`Money`):** All monetary quantities use `IpPlatform.BuildingBlocks.Domain.Money` (`long AmountMinorUnits`, `string Currency`). `float` and `double` properties are banned across all Domain and Application assemblies by `DependencyRuleTests.DomainAndApplication_DoNotExposeFloatOrDoubleProperties`.
3. **Golden Rule #1 — No Silent Payments:** Outbound PTO or bank disbursement is rejected unless `IP_MANAGER` explicitly recorded `INSTRUCTED_PAY` **and** `FINANCE_APPROVER` explicitly transitioned the order to `APPROVED`.
4. **Golden Rule #2 — "Sent" Is Not "Paid":** Synchronous HTTP `200`/`202` responses or SFTP file drops never mark an obligation `CONFIRMED_PAID`. PTO finality requires a verified receipt PDF (`ReconcileReceiptCommand`), and full cash finality upgrades `CashReconciliationStatus` from `RECEIPT_VERIFIED_AWAITING_BAI2` → `CASH_RECONCILED` via ANSI X9 BAI2 3-way matching.
5. **Golden Rule #3 — Never Auto-Retry Timeouts:** Network timeouts (`TimeoutException`, HTTP `408`/`504`, missing SFTP ack) transition the transaction to `AWAITING_CONFIRMATION` (or `AWAITING_GATEWAY_CONFIRMATION`) — never blind re-submission — and trigger read-only status inquiry or Platform Ops triage. Controlled retries explicitly increment `AttemptCount` and mint a new `IdempotencyKey` (`{orderId:N}:{attempt}`).
6. **Golden Rule #4 — Immutable Audit History:** `AuditSaveChangesInterceptor` captures `before_json` and `after_json` snapshots inside the caller's PostgreSQL transaction into `ops.audit_entries`, where trigger `trg_audit_entries_immutable` blocks `UPDATE` and `DELETE` at the database engine layer.
7. **Golden Rule #5 — Honest Accounting Separation:** Software subscription fees (`SUBSCRIPTION` on `tenancy.software_invoices`) are strictly separated from transactional renewal invoices (`payments.renewal_invoices`), which itemize `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE`.

---

## 1. System & Module Low-Level Design (`[IMPLEMENTED]`)

### 1.1 Solution Topology & Clean Architecture Dependency Graph

The backend solution (`backend/IpPlatform.slnx`) comprises **21 `.NET 11` projects** (`16` source projects + `5` test projects) compiled as a **Modular Monolith** hosted by `IpPlatform.Host.Api`. Cross-module assembly references are prohibited across all four Bounded Contexts (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) and verified on every build by **44 fitness tests** in `backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs` (including pure Domain rules, zero `float`/`double`, zero raw PCI card/account property names, zero `HttpClient` in `Payments.Application`, and `Org.BouncyCastle`/`Azure.Security.KeyVault` restricted strictly to `Infrastructure`).

```mermaid
flowchart TB
    subgraph Host["Presentation & Composition Root (backend/src/Host.Api)"]
        API["IpPlatform.Host.Api<br/>41 Minimal API Endpoints + Middleware + OutboxRelayWorker"]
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
        BBA["BuildingBlocks.Application<br/>IRepository, IUnitOfWork, IRequestContext, IFileStorageService, 7 IntegrationEvents"]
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
| **`BuildingBlocks.Domain`** | `.../Roles.cs` | Constants `SYSTEM`, `COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS` (normalizes `OPS_ADMIN` → `PLATFORM_OPS` in `RequestContextMiddleware`). |
| **`BuildingBlocks.Application`** | `.../Abstractions/CoreAbstractions.cs` | `IRequestContext` (`TenantId`, `ActorId`, `Role`, `CorrelationId`), `IRequestContextSetter`, `IIntegrationEvent`, `IOutboxWriter`, `IUnitOfWork`, `IRepository<TAggregate, TId>`. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IAuditEntryWriter.cs` | `IAuditEntryWriter.WriteAsync(DbConnection, DbTransaction?, IReadOnlyList<AuditWriteRequest>, CancellationToken)` for same-transaction cross-schema audit inserts. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IFileStorageService.cs` | `IFileStorageService` (`UploadAsync`, `DownloadAsync`) + `IDocumentAttachmentRecorder` cross-module contract for storing generated Receipt PDFs. |
| **`BuildingBlocks.Application`** | `.../Abstractions/IExceptionTicketService.cs` | `IExceptionTicketService` (`CreateAsync`, `GetByIdAsync`, `ResolveAsync`) + `ExceptionTicketSummary` DTO allowing `Payments` to open/close `ops.exception_tickets` without referencing `OpsAudit`. |
| **`BuildingBlocks.Application`** | `.../IntegrationEvents/PlatformIntegrationEvents.cs` | **7 immutable integration event records:** `DocketEventVerifiedIntegrationEvent`, `RenewalApprovedIntegrationEvent`, `CheckPtoStatusIntegrationEvent`, `RenewalConfirmedIntegrationEvent`, `PaymentExceptionRaisedIntegrationEvent`, `CheckPaymentRailStatusIntegrationEvent`, `InvoiceFundedIntegrationEvent`. |
| **`BuildingBlocks.Infrastructure`** | `.../Persistence/UnitOfWorkBase.cs` | `UnitOfWorkBase<TContext>` wrapping `SaveChangesAsync` in an explicit `BeginTransactionAsync` when uncommitted work spans aggregate persistence + `AuditSaveChangesInterceptor` SQL writes. |
| **`BuildingBlocks.Infrastructure`** | `.../Persistence/AuditSaveChangesInterceptor.cs` | EF Core `SaveChangesInterceptor` serializing scalar, complex, and owned properties into `before_json` / `after_json` and writing deterministic action codes (`DOCKET_EVENT_VERIFIED`, `RENEWAL_APPROVED`, `RENEWAL_CONFIRMED_PAID`, `SOFTWARE_INVOICE_PAID`, `RENEWAL_INVOICE_PAID`, `POSITIVE_PAY_DECIDED_*`, `CASH_RECONCILED_3WAY`, `SUSPENSE_ENTRY_CREATED`, etc.) via `IAuditEntryWriter`. |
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
        +MarkPaid(DateTimeOffset paidAtUtc)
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
        +SlaPriority Priority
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

#### B. `Docketing` (`BR-02`, `BR-09`) & Core `Payments` (`BR-03`–`BR-06`, `BR-08`) Domain Class Diagram

```mermaid
classDiagram
    class IpAsset {
        <<AggregateRoot>>
        +Guid TenantId
        +AssetType AssetType
        +JurisdictionCode Jurisdiction
        +string Title
        +string OfficialNumber
        +DateOnly FilingDate
        +DateOnly GrantDate
        +AssetStatus Status
        +Create(Guid tenantId, AssetType type, JurisdictionCode jur, string title, string num, DateOnly grantDate, DateOnly filingDate, DateTimeOffset nowUtc)$ IpAsset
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
        +CreateUnverified(...)$ DocketEvent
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
        +CalculateInitialEvents(IpAsset asset, DateOnly asOfDate, DateTimeOffset nowUtc)$ IReadOnlyList~DocketEvent~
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
        +CashReconciliationStatus CashReconciliationStatus
        +int AttemptCount
        +Guid ConfirmedReceiptDocumentId
        +CreateEstimated(...)$ RenewalOrder
        +Instruct(RenewalDecision decision, string actorId, string actorRole, DateTimeOffset nowUtc)
        +Approve(string actorId, string actorRole, DateTimeOffset nowUtc)
        +MarkDispatched(DateTimeOffset nowUtc) IdempotencyKey
        +MarkAwaitingConfirmation(string note, DateTimeOffset nowUtc)
        +MarkException(string reason, DateTimeOffset nowUtc)
        +ConfirmPaid(Guid receiptDocId, string externalRef, Money actualPto, Money actualAgent, DateTimeOffset nowUtc)
        +MarkCashReconciled(DateTimeOffset nowUtc)
        +MarkCashVarianceException(string reason, DateTimeOffset nowUtc)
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
        +MarkPaid(DateTimeOffset paidAtUtc)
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

#### C. Treasury, Payment Rails, Positive Pay & BAI2 Domain Class Diagram (`Slices 5–8` `[IMPLEMENTED]`)

```mermaid
classDiagram
    class TenantPaymentInstrument {
        <<AggregateRoot>>
        +Guid TenantId
        +PaymentInstrumentType InstrumentType
        +string ExternalToken
        +string BrandOrBankName
        +string Last4
        +string RoutingLast4
        +InstrumentVerificationStatus VerificationStatus
        +int FailedMicroDepositAttempts
        +RegisterCard(...)$ TenantPaymentInstrument
        +RegisterAchBank(...)$ TenantPaymentInstrument
        +VerifyMicroDeposits(long a, long b, DateTimeOffset nowUtc)
    }

    class PaymentInstruction {
        <<AggregateRoot>>
        +Guid TenantId
        +PaymentRail Rail
        +PaymentDirection Direction
        +Guid InstrumentId
        +Guid InvoiceId
        +string InvoiceKind
        +AchSecCode SecCode
        +Money Amount
        +PaymentInstructionStatus Status
        +int AttemptCount
        +string ExternalTransactionId
        +CreateCardAuthorization(...)$ PaymentInstruction
        +CreateAchTransfer(...)$ PaymentInstruction
        +RecordAuthorized(string extTxId, DateTimeOffset nowUtc)
        +RecordCaptured(string extTxId, DateTimeOffset nowUtc)
        +RecordAcceptedByOdfi(string extTxId, DateTimeOffset nowUtc)
        +RecordSettled(DateTimeOffset nowUtc)
        +RecordReturnedOrDisputed(string code, string detail, DateTimeOffset nowUtc)
    }

    class DisbursementBatch {
        <<AggregateRoot>>
        +Guid TenantId
        +DisbursementBatchRail Rail
        +string BatchNumber
        +DateOnly FileDate
        +FileIdModifier FileIdModifier
        +NachaEntryHash EntryHash
        +long TotalDebitMinorUnits
        +long TotalCreditMinorUnits
        +int RecordCount
        +string FileSha256
        +DisbursementBatchStatus Status
        +IReadOnlyCollection~DisbursementBatchItem~ Items
        +MarkUploaded(string remotePath, string sha256, DateTimeOffset nowUtc)
        +RecordBankAck(bool accepted, string detail, DateTimeOffset nowUtc)
        +IsAckOverdue(DateTimeOffset nowUtc) bool
    }

    class PositivePayIssueRecord {
        <<AggregateRoot>>
        +Guid TenantId
        +PositivePayInstrumentKind InstrumentKind
        +string SerialOrCompanyId
        +string PayeeName
        +Money AuthorizedAmount
        +PositivePayIssueStatus Status
    }

    class PositivePayException {
        <<AggregateRoot>>
        +Guid TenantId
        +string BankItemReference
        +PositivePayInstrumentKind InstrumentKind
        +Money PresentedAmount
        +string MismatchReason
        +DateTimeOffset CutoffAtUtc
        +PositivePayDecisionStatus Status
        +string IngestedByActorId
        +string DecidedByActorId
        +RecordDecision(PositivePayDecision decision, string actorId, string role, string notes, DateTimeOffset nowUtc)
        +EnforceCutoffDefaultReturn(DateTimeOffset nowUtc) bool
    }

    class Bai2StatementFile {
        <<AggregateRoot>>
        +Guid TenantId
        +string SenderId
        +string ReceiverId
        +string FileId
        +DateOnly AsOfDate
        +string FileSha256
        +long OpeningLedgerMinorUnits
        +long ClosingLedgerMinorUnits
        +long TotalCreditsMinorUnits
        +long TotalDebitsMinorUnits
        +IReadOnlyCollection~Bai2TransactionLine~ Lines
    }

    class ThreeWayCashReconciliationEngine {
        <<DomainService>>
        +long VarianceToleranceMinorUnits = 2500$
        +Reconcile(Bai2StatementFile stmt, IReadOnlyList~RenewalOrder~ orders, DateTimeOffset nowUtc)$ ThreeWayReconciliationResult
    }

    class CashReconciliationMatch {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid Bai2TransactionLineId
        +Guid RenewalOrderId
        +CashMatchPass MatchPass
        +long VarianceMinorUnits
        +Guid VarianceJournalLineId
    }

    class SuspenseLedgerEntry {
        <<AggregateRoot>>
        +Guid TenantId
        +Guid Bai2TransactionLineId
        +SuspenseEntryType SuspenseType
        +Money Amount
        +SuspenseStatus Status
        +Resolve(SuspenseStatus resolution, string actorId, string notes, DateTimeOffset nowUtc)
    }

    TenantPaymentInstrument "1" <-- "0..*" PaymentInstruction : InstrumentId
    Bai2StatementFile "1" *-- "1..*" Bai2TransactionLine
    ThreeWayCashReconciliationEngine ..> Bai2StatementFile : matches
    ThreeWayCashReconciliationEngine ..> CashReconciliationMatch : creates
    ThreeWayCashReconciliationEngine ..> SuspenseLedgerEntry : routes unmatched
```

---

### 1.3 Module-by-Module Catalog: Commands, Queries, Ports & Adapters (`[IMPLEMENTED]`)

#### 1.3.1 `Tenancy` Bounded Context (`backend/src/Modules/Tenancy/`)

- **Domain (`IpPlatform.Modules.Tenancy.Domain`):**
  - Aggregates & Entities: `Tenant` (`Aggregates/Tenant.cs`), `Subscription` (`Aggregates/Subscription.cs`, `StandardPlanMonthlyMinorUnits = 50_000L` = `\$500.00` USD), `SoftwareInvoice` (`Aggregates/SoftwareInvoice.cs` with `MarkPaid`), `InvoiceLineItem` (`Entities/InvoiceLineItem.cs`).
  - Value Objects & Enums: `BillingCycle` (`ValueObjects/BillingCycle.cs`), `PaymentMethodSummary` (`ValueObjects/PaymentMethodSummary.cs` — `Brand`, `Last4`, `ExternalToken`), `TenantStatus` (`ACTIVE`, `SUSPENDED`), `PlanTier` (`STANDARD`), `SubscriptionStatus` (`ACTIVE`, `CANCELED`), `InvoiceType` (`SOFTWARE`, `RENEWAL`), `InvoiceStatus` (`ISSUED`, `PAID`, `VOID`), `LineItemCategory` (`SUBSCRIPTION`, `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`).
- **Application (`IpPlatform.Modules.Tenancy.Application`):**
  - Commands/Queries: `OnboardTenantCommand` + `OnboardTenantCommandValidator` + `OnboardTenantCommandHandler` (enforces `Roles.System`, normalizes legal-name uniqueness check, creates `Tenant`, `Subscription`, `SoftwareInvoice`, and enqueues `TenantOnboardedIntegrationEvent` into `tenancy.outbox_messages`), `GetInvoicesQuery` + `GetInvoicesQueryHandler` (restricted to `COMPANY_ADMIN` and `FINANCE_APPROVER`).
  - Ports (`Ports/TenancyPorts.cs`): `ITenantRepository`, `ISubscriptionRepository`, `ISoftwareInvoiceRepository`, `ITenancyUnitOfWork : IUnitOfWork, IOutboxWriter`.
- **Infrastructure (`IpPlatform.Modules.Tenancy.Infrastructure`):**
  - `TenancyDbContext`, `TenancyUnitOfWork`, `TenantRepository`, `SubscriptionRepository`, `SoftwareInvoiceRepository`, `InvoiceFundedConsumer` (consumes `InvoiceFundedIntegrationEvent` to mark `SoftwareInvoice` `PAID` with `SOFTWARE_INVOICE_PAID` audit action), migration `20261225172119_InitialTenancy` (includes case-insensitive functional index `ux_tenants_legal_name_lower` on `LOWER(legal_name)`).

#### 1.3.2 `Docketing` Bounded Context (`backend/src/Modules/Docketing/`)

- **Domain (`IpPlatform.Modules.Docketing.Domain`):**
  - Aggregates: `IpAsset` (`AssetType.PATENT`, `AssetType.TRADEMARK`), `DocketEvent` (`UNVERIFIED` → `VERIFIED` via `DocketEvent.CreateUnverified` & `Verify`), `DocumentAttachment` (`ASSET` / `PTO_TRANSACTION`, enforces `application/pdf`, `%PDF-` magic-header validation in handler, `<= 20 MB`, `char(64)` lowercase SHA-256 hex digest, filename sanitization).
  - Value Objects & Services: `JurisdictionCode` (`US`, `EP`, `JP`, `GB`, `DE`, `CA`, `AU`, etc.), `DeadlineWindow` (`WindowOpenDate`, `RawDueDate`, `DueDate`, `GraceEndDate`), `RuleVersion`, `DeterministicDeadlineCalculator`:
    - **U.S. Patent (`US-PAT-MAINT-V1`):** Pre-generates `US-3.5YR` (`open +36m`, `due +42m`), `US-7.5YR` (`+84m`/`+90m`), and `US-11.5YR` (`+132m`/`+138m`) from `grant_date`; 6-month grace period; Saturday/Sunday `DueDate` and `GraceEndDate` rolled forward to Monday (`RollOverWeekend`).
    - **EP Patent (`EP-PAT-ANNUAL-V1`):** Annual renewal (`EP-YR-03` through `EP-YR-20`) anchored to `filing_date ?? grant_date` at end-of-anniversary-month, opening 12 months prior with 6-month grace and automatic rollover (`CalculateNextWindow`) on payment confirmation.
    - **Generic Foreign Patent (`GENERIC-PAT-ANNUAL-V1`):** Annual renewal (`{JUR}-ANN-01` through `{JUR}-ANN-20`) from `grant_date`, opening 6 months prior with 6-month grace and automatic rollover.
    - **Trademark (`TM-RENEWAL-V1`):** 10-year renewal cycles (`TM-10YR`, `TM-20YR`, …) from `grant_date`, opening 6 months prior with 6-month grace and automatic rollover.
- **Application (`IpPlatform.Modules.Docketing.Application`):**
  - Commands/Queries: `CreateAssetCommand`, `VerifyDocketEventCommand` (`IP_MANAGER` only; enqueues `DocketEventVerifiedIntegrationEvent`), `UploadDocumentCommand` (checks `%PDF-` signature, `<= 20 MB`, streams to `IFileStorageService` which computes SHA-256 in one pass, persists `DocumentAttachment`), `RollOverDocketCommand` (idempotently creates next `UNVERIFIED` window when a renewal is confirmed), `DownloadDocumentQuery` (returns `404` on cross-tenant access), `ListAssetsQuery`.
  - Ports (`Ports/DocketingPorts.cs`): `IIpAssetRepository`, `IDocketEventRepository`, `IDocumentAttachmentRepository`, `IDocketingUnitOfWork : IUnitOfWork, IOutboxWriter`.
- **Infrastructure (`IpPlatform.Modules.Docketing.Infrastructure`):**
  - `DocketingDbContext`, `DocketingUnitOfWork`, `AzureBlobStorageService` (`Storage/AzureBlobStorageService.cs` — uses `ConnectionString` locally against Azurite container `ip-documents`, or `AccountName` + `DefaultAzureCredential` Workload Identity on AKS; blob key `tenants/{tenantId:N}/{normalizedOwnerType}/{documentId:N}.pdf` with `IncrementalHash` SHA-256 and defense-in-depth tenant prefix verification on `DownloadAsync`), `DocumentAttachmentRecorder` (implements `IDocumentAttachmentRecorder`), `RenewalConfirmedConsumer` (consumes `RenewalConfirmedIntegrationEvent` to invoke `RollOverDocketCommand`), migration `20261225191349_InitialDocketing`.

#### 1.3.3 `Payments` Bounded Context (`backend/src/Modules/Payments/`)

- **Core Renewal Domain (`IpPlatform.Modules.Payments.Domain`):**
  - Aggregates & Entities: `RenewalOrder` (with `CashReconciliationStatus`), `PtoTransaction`, `RenewalInvoice` (with `MarkPaid`), `RenewalInvoiceLineItem`.
  - Value Objects & Services: `FeeBreakdown` (`PtoFee`, `AgentFee`, `ServiceFee`, `Total`), `IdempotencyKey` (`{renewalOrderId:N}:{attemptNumber}`), `FeeScheduleCalculator` (`Services/FeeScheduleCalculator.cs`):
    - **Channel Routing (`ResolveChannel`):** `US` → `PtoChannel.BULK_CSV`; `EP`, `GB`, `DE` → `PtoChannel.API_REST`; `JP` and all other jurisdictions → `PtoChannel.LOCAL_AGENT`.
    - **Deterministic Quote Table (USD minor units):**
      - `US` Patent: `US-3.5YR` = `200_000` PTO / `0` Agent / `15_000` Service (`\$2,150.00`); `US-7.5YR` = `376_000` / `0` / `15_000` (`\$3,910.00`); `US-11.5YR` = `770_000` / `0` / `15_000` (`\$7,850.00`).
      - `EP` / `GB` / `DE` Patent (`API_REST`): `120_000` PTO / `0` Agent / `15_000` Service (`\$1,350.00`).
      - `JP` / Foreign Patent (`LOCAL_AGENT`): `95_000` PTO / `15_000` Agent / `15_000` Service (`\$1,250.00`).
      - `TRADEMARK`: `52_500` PTO / `0` (or `15_000` for `LOCAL_AGENT`) / `15_000` Service (`\$675.00` or `\$825.00`).
    - **Fee Variance Tolerance:** `FeeVarianceToleranceMinorUnits = 2_500L` (`\$25.00`).
- **Core Renewal Application & 3 Mock PTO Adapters:**
  - Commands/Queries: `CreateRenewalOrderFromDocketCommand`, `InstructRenewalCommand` (`IP_MANAGER`), `ApproveRenewalCommand` (`FINANCE_APPROVER`), `DispatchRenewalCommand` (`RenewalApprovedConsumer` on queue `renewals-dispatch`), `DispatchBulkBatchCommand`, `CheckPtoStatusCommand`, `ReconcileReceiptCommand`, `ResolveExceptionCommand` (`PLATFORM_OPS`: `CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, `MANUAL_RECEIPT`), `ListRenewalsQuery`, `ListRenewalInvoicesQuery`.
  - 3 Mock PTO Adapters (`PtoAdapters/`):
    1. `MockApiPtoAdapter` (`API_REST`): `SUCCESS` (deterministic `%PDF-1.4` receipt via `MockReceiptPdfGenerator`), `TIMEOUT` (throws `TimeoutException` after storing in-flight record for read-only `CheckStatusAsync`), `HTTP_500`.
    2. `MockBulkPtoAdapter` (`BULK_CSV`): serializes batch CSV and uploads to `atmoz/sftp` (`localhost:2222:/upload`) via `SSH.NET`; supports `SUCCESS`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`.
    3. `MockAgentPtoAdapter` (`LOCAL_AGENT`): `SUCCESS` (`AwaitingConfirmation` pending manual Receipt PDF) and `FEE_VARIANCE` (`+\$120.00` surcharge exceeding `\$25.00` tolerance).
- **Slice 5 — Card & Corporate ACH REST API Rails (`[IMPLEMENTED]`):**
  - Domain: `TenantPaymentInstrument` (PCI-DSS SAQ-A tokenized `pm_cc_*` / `ba_tok_*` vault tokens, `PciSafetyGuard` raw-PAN guard, `AbaRoutingSummary` mod-10 checksum, 3-strike micro-deposit lockout), `PaymentInstruction` + `PaymentRailAttempt` (Card Auth → Capture → Dispute; ACH `CCD`/`CTX` → `ACCEPTED_BY_ODFI` → `SETTLED_PROVISIONAL` / `RETURNED` with `R01` max-2-retry cap & `R29` zero-retry debit-filter block), `AchSecCode`, `AchReturnReason`.
  - Application & Infrastructure: `RegisterPaymentInstrumentCommand`, `VerifyMicroDepositsCommand`, `AuthorizeCardPaymentCommand`, `CaptureCardPaymentCommand`, `InitiateAchTransferCommand`, `ProcessPaymentWebhookCommand`, `InquirePaymentRailStatusCommand`, `ListPaymentInstrumentsQuery`, `ListPaymentInstructionsQuery`; `MockCardPaymentRailAdapter`, `MockAchApiRailAdapter`, `HmacSha256WebhookVerifier` (`CryptographicOperations.FixedTimeEquals` + `±300s` replay window), `CheckPaymentRailStatusConsumer`, migration `20261226091245_AddCardAndAchApiRails`.
- **Slice 6 — NACHA (`CCD`/`CTX`) & Virtual Card PGP SFTP Batches (`[IMPLEMENTED]`):**
  - Domain: `DisbursementBatch` + `DisbursementBatchItem`, `NachaTraceNumber`, `NachaEntryHash` (rightmost-10-digit wrapping), `FileIdModifier` (`A`–`Z`, `0`–`9`), 45-minute ack timeout detection (`IsAckOverdue`).
  - Application & Infrastructure: `GenerateAndUploadNachaBatchCommand`, `GenerateAndUploadVirtualCardBatchCommand`, `IngestBankFunctionalAckCommand`, `IngestNachaReturnFileCommand`, `IngestVirtualCardSettlementFileCommand`, `ListDisbursementBatchesQuery`; `NachaFileGenerator` (strict 94-byte ASCII + block-10 `9999...` padding + `CTX` multi-addenda), `VirtualCardBatchFileGenerator` (`H`/`D`/`T`), `PgpCryptoService` (`BouncyCastle.Cryptography` `2.7.0` OpenPGP AES-256 + SHA-256 sign/verify + `ZeroMemory`), `SshNetBankSftpTransport` (auto-creates nested `/upload/*` paths, atomic `.part` rename + `.sha256` sidecars), migration `20261226092640_AddNachaAndVirtualCardBatches`.
- **Slice 7 — Positive Pay Controls (`[IMPLEMENTED]`):**
  - Domain: `PositivePayIssueRecord`, `PositivePayException` (enforcing `FINANCE_APPROVER` + `SEPARATION_OF_DUTIES_VIOLATION` on `PAY` overrides and T-15m fail-closed `AUTO_RETURNED_AT_CUTOFF`), `BankCutoffWindow`.
  - Application & Infrastructure: `TransmitPositivePayIssueBatchCommand`, `IngestPositivePayExceptionsCommand`, `DecidePositivePayExceptionCommand`, `EnforcePositivePayCutoffDefaultsCommand`, `ListPositivePayExceptionsQuery`, `PositivePayIssueFileGenerator`, `PositivePayDecisionFileGenerator`, `TimeProvider.System` injection, migration `20261226093131_AddPositivePayControls`.
- **Slice 8 — ANSI X9 BAI2 Parser, 3-Way Cash Reconciliation & Suspense Ledger (`[IMPLEMENTED]`):**
  - Domain: `Bai2StatementFile`, `Bai2TransactionLine`, `CashReconciliationMatch`, `VarianceJournalLine`, `SuspenseLedgerEntry`, `ThreeWayCashReconciliationEngine` (4-pass exact / batch / `<= 2_500L` tolerance / Suspense routing), and `RenewalOrder.CashReconciliationStatus` (`RECEIPT_VERIFIED_AWAITING_BAI2` → `CASH_RECONCILED` requiring Leg 3 Receipt PDF).
  - Application & Infrastructure: `IngestBai2StatementCommand`, `ResolveSuspenseEntryCommand`, `GetCashReconciliationSummaryQuery`, `ListSuspenseEntriesQuery`, `AnsiBai2StatementParser` (fail-closed `01`..`99` + `88` continuations with ANSI trailing-empty-field padding on `03`), migration `20261226093629_AddBai2AndThreeWayReconciliation`.

#### 1.3.4 `OpsAudit` Bounded Context (`backend/src/Modules/OpsAudit/`)

- **Domain (`IpPlatform.Modules.OpsAudit.Domain`):**
  - Aggregates: `AuditEntry` (insert-only, zero mutator methods), `ExceptionTicket` (`OPEN` → `RESOLVED`).
  - Value Objects & Enums (`Enums/OpsEnums.cs`): `ActorContext`, `SlaPriorityCalculator` (`<= 7` days to `DueDate` → `SlaPriority.CRITICAL`; `<= 30` days → `HIGH`; `<= 60` days → `MEDIUM`; `> 60` days → `LOW`), and **23 `ExceptionCategory` values**:
    - Core PTO (`6`): `PAYMENT_TIMEOUT`, `HTTP_ERROR`, `INSUFFICIENT_FUNDS`, `PARTIAL_BATCH_FAILURE`, `FEE_VARIANCE`, `AGENT_DELAY`
    - Slice 5 Card/ACH (`9`): `CARD_DECLINE_HARD`, `CARD_DECLINE_SOFT`, `CARD_CHARGEBACK`, `ACH_RETURN_R01`, `ACH_RETURN_R02`, `ACH_RETURN_INVALID_ACCOUNT`, `ACH_DEBIT_FILTER_R29`, `ACH_NOC_RECEIVED`, `PAYMENT_RAIL_TIMEOUT`
    - Slice 6 SFTP Batches (`3`): `NACHA_SYNTAX_REJECT`, `NACHA_ACK_TIMEOUT`, `VIRTUAL_CARD_SETTLEMENT_VARIANCE`
    - Slice 7 Positive Pay (`1`): `POSITIVE_PAY_EXCEPTION`
    - Slice 8 BAI2 Reconciliation (`4`): `BAI2_CORRUPT_CONTROL_TOTAL`, `UNMATCHED_BANK_CASH`, `CASH_SETTLEMENT_VARIANCE`, `STALE_MISSING_BAI2_SETTLEMENT`
- **Application & Infrastructure:**
  - `ListExceptionsQuery`, `OpsAuditDbContext`, `SqlAuditEntryWriter` (raw parameterized `NpgsqlCommand` `INSERT INTO ops.audit_entries` reusing active `DbConnection` + `DbTransaction`), `ExceptionTicketService`, migrations `20261225172118_InitialOpsAudit` (with PL/pgSQL trigger `trg_audit_entries_immutable`) and `20261225193308_AddExceptionTickets`.

---

### 1.4 PostgreSQL 16 Physical Schema, Constraints & Fail-Closed Query Filters (`[IMPLEMENTED]`)

All **29 tables** live in a single PostgreSQL 16 database (`ip_platform`) partitioned across **4 schema namespaces** (`tenancy`: 5, `docketing`: 4, `payments`: 18, `ops`: 2). Foreign keys never cross schema boundaries.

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
| `ops.audit_entries` | `id` (`uuid`) | `ix_audit_entries_tenant_occurred` (`tenant_id ASC, occurred_at_utc DESC`), `ix_audit_entries_tenant_id` | Trigger `trg_audit_entries_immutable` → `ops.prevent_audit_mutation()` blocks `UPDATE`/`DELETE` | Explicit `Where(x => x.TenantId == tenantId)` in `AuditEntryRepository` |
| `ops.exception_tickets` | `id` (`uuid`) | `ix_exception_tickets_tenant_status_due` (`tenant_id, status, due_date`), `ix_exception_tickets_tenant_id` | `channel` (`varchar(24)`) | Explicit `Where(x => x.TenantId == tenantId)` in `ExceptionTicketRepository` & `ExceptionTicketService` |

---

### 1.5 Critical Sequence Diagrams (`BR-01`–`BR-09` & Slices 5–8) (`[IMPLEMENTED]`)

#### Flow A (`BR-01`, `BR-08`): Tenant Onboarding, `\$500/mo` Subscription & `SOFTWARE` Invoice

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

    IPM->>API: POST /api/v1/assets (EP Patent, FilingDate/GrantDate)
    API->>DockUoW: IpAsset.Create + DeterministicDeadlineCalculator.CalculateInitialEvents (EP-YR-XX UNVERIFIED)
    DockUoW-->>IPM: 201 Created (Asset + UNVERIFIED DocketEvents + ops.audit_entries)

    IPM->>API: POST /api/v1/documents (ownerType=ASSET, %PDF- multipart)
    API->>API: Validate %PDF- header, <=20MB
    API->>Blob: UploadAsync("tenants/{tenantId:N}/asset/{docId:N}.pdf") (single-pass SHA-256)
    API->>DockUoW: Save DocumentAttachment + ops.audit_entries (DOCUMENT_ATTACHED)
    DockUoW-->>IPM: 201 Created (X-Document-Sha256 ready for download)

    IPM->>API: POST /api/v1/docket-events/{id}/verify (X-Role: IP_MANAGER)
    API->>DockUoW: DocketEvent.Verify() + Enqueue(DocketEventVerifiedIntegrationEvent) + SaveChangesAsync()
    DockUoW-->>IPM: 200 OK

    Relay->>DockUoW: Poll unprocessed docketing.outbox_messages
    Relay->>Bus: Publish(DocketEventVerifiedIntegrationEvent)
    Bus->>PayH: Consume -> FeeScheduleCalculator.CalculateQuote(EP -> 120000 PTO + 15000 Service)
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
    Note over Disp,PayUoW: Golden Rule #2: Committed as DISPATCHED before network call
    Disp->>PTO: SubmitPaymentAsync(PtoPaymentRequest with IdempotencyKey)
    PTO-->>Disp: PtoSubmissionResult(ConfirmedWithReceipt, PdfBytes, ActualPtoFee)
    Disp->>Rec: Send(ReconcileReceiptCommand)
    Rec->>Blob: RecordGeneratedPdfAsync(ownerType=PTO_TRANSACTION, ReceiptPdfBytes, SHA-256)
    Rec->>PayUoW: RenewalOrder.ConfirmPaid() (CashReconciliationStatus=RECEIPT_VERIFIED_AWAITING_BAI2) + RenewalInvoice.IssueForConfirmedOrder()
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
    Disp->>ExSvc: CreateAsync(Category = PAYMENT_TIMEOUT, SlaPriorityCalculator -> CRITICAL/HIGH)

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

#### Flow E (`Slice 5`): Tokenized Card / Corporate ACH (`CCD`/`CTX`) Funding & Signed HMAC-SHA256 Webhook

```mermaid
sequenceDiagram
    autonumber
    actor Fin as Finance Approver (/renewals)
    participant API as PaymentRailEndpoints
    participant Rail as MockCard / MockAchApi Adapter
    participant PayUoW as PaymentsUnitOfWork
    participant Hmac as HmacSha256WebhookVerifier
    participant Bus as MassTransit (Outbox -> RabbitMQ)
    participant Ten as Tenancy InvoiceFundedConsumer

    Fin->>API: POST /api/v1/payment-instruments (pm_cc_* or ba_tok_* + 9-digit ABA)
    API->>PayUoW: PciSafetyGuard + AbaRoutingSummary -> Save TenantPaymentInstrument
    Fin->>API: POST /api/v1/payments/instructions (CREDIT_CARD_API or ACH_API CCD/CTX)
    API->>Rail: ExecuteAsync(IdempotencyKey)
    Rail-->>API: AUTHORIZED (Card) or ACCEPTED_BY_ODFI (ACH — Golden Rule #2)
    API->>PayUoW: Persist PaymentInstruction + PaymentRailAttempt

    Note over Hmac,API: Asynchronous Gateway / ODFI Settlement Callback
    Rail->>API: POST /api/v1/webhooks/payments/{provider} (X-Gateway-Timestamp + X-Gateway-Signature)
    API->>Hmac: FixedTimeEquals(HMAC-SHA256, ±300s replay window)
    API->>PayUoW: Check/Stage payments.inbound_webhook_events (dedup by provider_event_id)
    alt payment_intent.captured / ach.transfer.settled
        API->>PayUoW: Mark SETTLED + Enqueue(InvoiceFundedIntegrationEvent)
        Bus->>Ten: InvoiceFundedConsumer -> SoftwareInvoice.MarkPaid() + Audit(SOFTWARE_INVOICE_PAID)
    else charge.dispute.created / ach.transfer.returned (R01/R02/R29)
        API->>PayUoW: Mark RETURNED/DISPUTED + Open ops.exception_tickets (CARD_CHARGEBACK / ACH_DEBIT_FILTER_R29)
    end
```

#### Flow F (`Slices 6–8`): PGP SFTP NACHA/Virtual Card, Positive Pay Cutoff & BAI2 3-Way Cash Reconciliation

```mermaid
sequenceDiagram
    autonumber
    actor Fin as Finance / Ops (/ops)
    participant API as Batch / PositivePay / Bai2 Endpoints
    participant PGP as PgpCryptoService (BouncyCastle AES-256)
    participant SFTP as SshNetBankSftpTransport (atmoz/sftp)
    participant Bai2 as AnsiBai2StatementParser + ThreeWayCashReconciliationEngine
    participant PayUoW as PaymentsUnitOfWork (payments + ops)

    Fin->>API: POST /api/v1/payments/batches/nacha/dispatch (or virtual-card/dispatch)
    API->>PGP: Generate 94-char NACHA / VCard -> Encrypt & Sign OpenPGP
    API->>SFTP: Atomic .part -> rename + .sha256 sidecar (/upload/outbound/*)
    API->>PayUoW: Persist DisbursementBatch (UPLOADED_AWAITING_ACK)

    Fin->>API: POST /api/v1/payments/positive-pay/issues/transmit & /ops/positive-pay/exceptions/{id}/decide
    Note over API,PayUoW: PAY override requires FINANCE_APPROVER != IngestedByActorId;<br/>enforce-cutoff auto-RETURNs undecided items <= 15m before bank cutoff

    Fin->>API: POST /api/v1/ops/reconciliation/bai2/ingest (or /mocks/bai2/drop-and-ingest)
    API->>SFTP: Pull & decrypt /upload/inbound/bai2/*.pgp
    API->>Bai2: Validate 01..99 + 88 continuations (Opening + Credits - Debits == Closing)
    Bai2->>PayUoW: Pass 1-3: Upgrade RenewalOrder -> CASH_RECONCILED (+ VarianceJournalLine if <= $25)<br/>Pass 4: Route unmatched bank lines -> SuspenseLedgerEntry + ops.exception_tickets
```

---

### 1.6 Complete Minimal API Endpoint Catalog (`41` Endpoints Across `8` Files) (`[IMPLEMENTED]`)

Every `/api/v1/*` route (except `POST /api/v1/webhooks/payments/{provider}`) passes through `RequestContextMiddleware` (`X-Actor-Id`, `X-Role`, and `X-Tenant-Id` where tenant-scoped).

| Endpoint File | Method & Route | Allowed Roles | Handler / Purpose |
| :--- | :--- | :--- | :--- |
| `HealthEndpoints.cs` | `GET /health/live` | Public | Liveness probe (always `200 Healthy` when Kestrel is up) |
| `HealthEndpoints.cs` | `GET /health/ready` | Public | Readiness probe (`postgres`, `rabbitmq`, `blob_storage`) |
| `TenancyEndpoints.cs` | `POST /api/v1/tenants` | `SYSTEM` | `OnboardTenantCommand` (`Tenant` + `\$500` `Subscription` + `SOFTWARE` invoice) |
| `TenancyEndpoints.cs` | `GET /api/v1/invoices` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | Composition-root merge of `SOFTWARE` (`Tenancy`) + `RENEWAL` (`Payments`) invoices (`?type=`) |
| `DocketingEndpoints.cs` | `POST /api/v1/assets` | `IP_MANAGER`, `COMPANY_ADMIN` | `CreateAssetCommand` + `DeterministicDeadlineCalculator` |
| `DocketingEndpoints.cs` | `GET /api/v1/assets` | Tenant roles | `ListAssetsQuery` (nested `docketEvents` + `documents`) |
| `DocketingEndpoints.cs` | `POST /api/v1/documents` | `IP_MANAGER`, `COMPANY_ADMIN`, `PLATFORM_OPS` | `UploadDocumentCommand` (multipart PDF, `%PDF-`, `<= 20 MB`, SHA-256) |
| `DocketingEndpoints.cs` | `GET /api/v1/documents/{id}/download` | Tenant roles | `DownloadDocumentQuery` (`404` on cross-tenant, `X-Document-Sha256`, `nosniff`) |
| `DocketingEndpoints.cs` | `POST /api/v1/docket-events/{id}/verify` | `IP_MANAGER` | `VerifyDocketEventCommand` + `DocketEventVerifiedIntegrationEvent` |
| `PaymentsEndpoints.cs` | `GET /api/v1/renewals` | Tenant roles | `ListRenewalsQuery` (with `transactions` & `cashReconciliationStatus`) |
| `PaymentsEndpoints.cs` | `POST /api/v1/renewals/{id}/instruct` | `IP_MANAGER` | `InstructRenewalCommand` (`PAY` / `LAPSE`) |
| `PaymentsEndpoints.cs` | `POST /api/v1/renewals/{id}/approve` | `FINANCE_APPROVER` | `ApproveRenewalCommand` (Golden Rule #1 + `RenewalApprovedIntegrationEvent`) |
| `PaymentsEndpoints.cs` | `POST /api/v1/renewals/bulk/dispatch` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `DispatchBulkBatchCommand` (US `BULK_CSV` SFTP batch flush) |
| `PaymentsEndpoints.cs` | `GET /api/v1/ops/exceptions` | `PLATFORM_OPS`, `SYSTEM` | `ListExceptionsQuery` (sorted by `SlaPriority`, `DueDate`) |
| `PaymentsEndpoints.cs` | `POST /api/v1/ops/exceptions/{id}/resolve` | `PLATFORM_OPS` | `ResolveExceptionCommand` (`CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, `MANUAL_RECEIPT`) |
| `PaymentsEndpoints.cs` | `GET /api/v1/mocks/pto/modes` | `PLATFORM_OPS`, `SYSTEM` | Inspect active `InMemoryMockPtoModeStore` modes |
| `PaymentsEndpoints.cs` | `POST /api/v1/mocks/pto/{channel}/mode` | `PLATFORM_OPS`, `SYSTEM` | Toggle `API_REST` / `BULK_CSV` / `LOCAL_AGENT` failure modes |
| `PaymentRailEndpoints.cs` | `POST /api/v1/payment-instruments` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `RegisterPaymentInstrumentCommand` (tokenized `pm_cc_*` / `ba_tok_*`) |
| `PaymentRailEndpoints.cs` | `GET /api/v1/payment-instruments` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `ListPaymentInstrumentsQuery` |
| `PaymentRailEndpoints.cs` | `POST /api/v1/payment-instruments/{id}/verify-microdeposits` | `COMPANY_ADMIN`, `FINANCE_APPROVER` | `VerifyMicroDepositsCommand` (3-strike lockout) |
| `PaymentRailEndpoints.cs` | `POST /api/v1/payments/instructions` | `FINANCE_APPROVER`, `COMPANY_ADMIN` | `AuthorizeCardPaymentCommand` or `InitiateAchTransferCommand` (`CCD`/`CTX`) |
| `PaymentRailEndpoints.cs` | `GET /api/v1/payments/instructions` | `FINANCE_APPROVER`, `COMPANY_ADMIN`, `PLATFORM_OPS` | `ListPaymentInstructionsQuery` |
| `PaymentRailEndpoints.cs` | `POST /api/v1/payments/instructions/{id}/capture` | `FINANCE_APPROVER` | `CaptureCardPaymentCommand` |
| `PaymentRailEndpoints.cs` | `POST /api/v1/webhooks/payments/{provider}` | Public (HMAC-SHA256) | `HmacSha256WebhookVerifier` + `ProcessPaymentWebhookCommand` |
| `PaymentRailEndpoints.cs` | `GET /api/v1/mocks/rails/modes` | `PLATFORM_OPS`, `SYSTEM` | Inspect active `CREDIT_CARD_API` / `ACH_API` modes |
| `PaymentRailEndpoints.cs` | `POST /api/v1/mocks/rails/{rail}/mode` | `PLATFORM_OPS`, `SYSTEM` | Toggle Card/ACH failure modes (`TIMEOUT`, `RETURN_R29`, `CHARGEBACK`, etc.) |
| `PaymentRailEndpoints.cs` | `POST /api/v1/mocks/rails/simulate-webhook` | `PLATFORM_OPS`, `SYSTEM` | Dev helper that signs and delivers a real HMAC-SHA256 webhook |
| `DisbursementBatchEndpoints.cs` | `POST /api/v1/payments/batches/nacha/dispatch` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `GenerateAndUploadNachaBatchCommand` (`CCD`/`CTX` 94-char + PGP + SFTP) |
| `DisbursementBatchEndpoints.cs` | `POST /api/v1/payments/batches/virtual-card/dispatch` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `GenerateAndUploadVirtualCardBatchCommand` (`H`/`D`/`T` + PGP + SFTP) |
| `DisbursementBatchEndpoints.cs` | `GET /api/v1/payments/batches` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `ListDisbursementBatchesQuery` |
| `DisbursementBatchEndpoints.cs` | `POST /api/v1/mocks/bank-sftp/simulate-inbound` | `PLATFORM_OPS`, `SYSTEM` | Drops PGP-signed `ACK`, `NAK`, `NACHA_RETURN` (`799`), or `VCARD_SETTLEMENT` & ingests |
| `PositivePayEndpoints.cs` | `POST /api/v1/payments/positive-pay/issues/transmit` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `TransmitPositivePayIssueBatchCommand` |
| `PositivePayEndpoints.cs` | `GET /api/v1/ops/positive-pay/exceptions` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `ListPositivePayExceptionsQuery` |
| `PositivePayEndpoints.cs` | `POST /api/v1/ops/positive-pay/exceptions/{id}/decide` | `FINANCE_APPROVER` (`PAY`), `PLATFORM_OPS` (`RETURN`) | `DecidePositivePayExceptionCommand` (separation-of-duties on `PAY`) |
| `PositivePayEndpoints.cs` | `POST /api/v1/ops/positive-pay/enforce-cutoff` | `PLATFORM_OPS`, `SYSTEM` | `EnforcePositivePayCutoffDefaultsCommand` (`T-15m` fail-closed `RETURN`) |
| `PositivePayEndpoints.cs` | `POST /api/v1/mocks/positive-pay/simulate-exception` | `PLATFORM_OPS`, `SYSTEM` | Drops PGP-signed Positive Pay exception file onto SFTP & ingests |
| `Bai2ReconciliationEndpoints.cs` | `POST /api/v1/ops/reconciliation/bai2/ingest` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `IngestBai2StatementCommand` (SFTP poll or direct raw BAI2 payload) |
| `Bai2ReconciliationEndpoints.cs` | `GET /api/v1/ops/reconciliation/summary` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `GetCashReconciliationSummaryQuery` |
| `Bai2ReconciliationEndpoints.cs` | `GET /api/v1/ops/reconciliation/suspense` | `PLATFORM_OPS`, `FINANCE_APPROVER` | `ListSuspenseEntriesQuery` |
| `Bai2ReconciliationEndpoints.cs` | `POST /api/v1/ops/reconciliation/suspense/{id}/resolve` | `FINANCE_APPROVER`, `PLATFORM_OPS` | `ResolveSuspenseEntryCommand` (`ALLOCATED`, `WRITTEN_OFF`, `REFUNDED`) |
| `Bai2ReconciliationEndpoints.cs` | `POST /api/v1/mocks/bai2/drop-and-ingest` | `PLATFORM_OPS`, `SYSTEM` | Encrypts raw BAI2 via PGP, uploads to SFTP `/upload/inbound/bai2`, & ingests |

---

### 1.7 `Angular 22` Frontend Low-Level Design (`[IMPLEMENTED]`)

The SPA (`frontend/src/app/`) uses **Angular 22 Standalone Components**, **Zoneless Signals** (`signal`, `computed`, `effect`), **Signal Forms** (`@angular/forms/signals`), strict TypeScript, and `ChangeDetectionStrategy.OnPush`:

| Layer | File Path | Responsibility |
| :--- | :--- | :--- |
| **Shell & Routing** | `app.ts`, `app.routes.ts`, `app.config.ts` | Lazy-loaded routes: `/onboarding`, `/portfolio`, `/renewals`, `/ops`; registers `provideHttpClient(withInterceptors([tenantContextInterceptor]))`. |
| **Core Context & Auth** | `core/services/session-context.service.ts`, `core/components/dev-role-switcher.component.ts`, `core/interceptors/tenant-context.interceptor.ts` | Persists dev session (`tenantId`, `actorId`, `role`) in `localStorage` (`ip_platform_dev_session`) and injects `X-Tenant-Id`, `X-Actor-Id`, `X-Role` headers onto `/api/v1/*` requests. |
| **Money Formatting** | `core/pipes/money.pipe.ts` | Converts integer `AmountMinorUnits` (`long`) + `currency` into formatted display currency (zero float math in domain state). |
| **API Clients & Models** | `core/services/{tenancy,docketing,payments}-api.service.ts`, `core/models/{auth,tenancy,docketing,payments}.models.ts` | Typed `HttpClient` wrappers covering all 39 `/api/v1/*` endpoints (plus Blob PDF download helper). |
| **Feature: Onboarding** | `features/onboarding/onboarding-page.component.ts` | Tenant onboarding Signal Form (`BR-01`) displaying the `\$500.00` `SOFTWARE` invoice and one-click tenant switcher. |
| **Feature: Portfolio** | `features/portfolio/portfolio-page.component.ts` | Asset list, calculated `UNVERIFIED`/`VERIFIED` deadlines, Grant PDF upload/download, and `IP_MANAGER` "Verify Deadline" trigger (`BR-02`, `BR-09`). |
| **Feature: Renewals** | `features/renewals/renewals-page.component.ts` | `IP_MANAGER` Pay/Lapse controls, `FINANCE_APPROVER` sign-off, 3-way `CashReconciliationStatus` badge, Receipt PDF download, separated `SOFTWARE`/`RENEWAL` invoice tabs, and Slice 5 Tokenized Card/ACH vault & funding controls. |
| **Feature: Platform Ops** | `features/ops/ops-page.component.ts` | SLA-prioritized Exception Queue, Mock PTO & Card/ACH mode switchers, Signed HMAC Webhook simulator, Slice 6 Treasury SFTP Batches panel, Slice 7 Positive Pay Cutoff Queue, and Slice 8 BAI2 3-Way Reconciliation & Suspense Ledger. |

---

### 1.8 Cross-Cutting Pipeline, Messaging, Health & Local vs. Azure/AKS Parity (`[IMPLEMENTED]`)

- **HTTP Middleware Pipeline Order (`Host.Api/Program.cs`):**
  1. `ExceptionHandlingMiddleware` — converts `DomainException` and `FluentValidation.ValidationException` into RFC 7807 `application/problem+json` with machine-readable `code`.
  2. `UseCors("Frontend")` — exposes `X-Correlation-Id`, `X-Document-Sha256`, and `Content-Disposition`.
  3. `RequestContextMiddleware` — extracts and validates `X-Actor-Id`, `X-Role` (normalizing `OPS_ADMIN` → `PLATFORM_OPS`), `X-Tenant-Id`, and mints UUIDv7 `X-Correlation-Id` when omitted (bypasses actor/tenant headers on `/health/*` and `/api/v1/webhooks/*`).
- **MassTransit Consumers (`6` consumers):** `DocketEventVerifiedConsumer`, `RenewalApprovedConsumer` (explicit queue **`renewals-dispatch`** matching KEDA `ScaledObject`), `CheckPtoStatusConsumer`, `CheckPaymentRailStatusConsumer`, `RenewalConfirmedConsumer`, and `InvoiceFundedConsumer`.
- **Transactional Outbox Relay (`OutboxRelayWorker`):** Polls `DocketingDbContext.OutboxMessages` and `PaymentsDbContext.OutboxMessages` every `250 ms` (batch `25`, max retries `10`, using `IgnoreQueryFilters()`) and publishes to MassTransit.
- **Local vs. Azure/AKS Configuration Parity:**

| Capability | Local Docker Compose (`infra/docker-compose.yml`) | Azure / AKS (`infra/terraform/` + `infra/helm/ip-platform/`) |
| :--- | :--- | :--- |
| **Database** | `postgres:16-alpine` (`localhost:5432`) | Azure Database for PostgreSQL Flexible Server 16 (VNet-delegated, Private DNS, `SSL Mode=Require`) |
| **Message Broker** | `rabbitmq:3-management-alpine` (`5672`/`15672`) | Azure Service Bus Premium (`local_auth_enabled = false`, Private Endpoint, queue `renewals-dispatch`, KEDA `ScaledObject` `2..10` replicas) |
| **PDF Blob Storage** | `mcr.microsoft.com/azure-storage/azurite` (`10000`, `ip-documents`) | Azure Blob Storage ZRS (`shared_access_key_enabled = false`, Private Endpoint, `DefaultAzureCredential` Workload Identity) |
| **SFTP Bank / PTO Feeds** | `atmoz/sftp:latest` (`2222`, `/upload/outbound/*`, `/upload/inbound/*`) | Bank/PTO SFTP gateway + Key Vault CSI OpenPGP signing/encryption keys |
| **Secrets & Identity** | `appsettings.Development.json` / `infra/.env` | Azure Key Vault (`rbac_authorization_enabled = true`) + CSI `SecretProviderClass` + Federated Workload Identity (zero static secrets) |

---

## 2. Slices 5–8 Seam Integration & Remaining Hardening Gaps

### 2.1 How Implemented Slices (`Slices 5–8`) Plug Into Core Seams (`[IMPLEMENTED]`)

```mermaid
flowchart LR
    subgraph Core["Core Monolith Seams (Slices 0–3)"]
        RO["payments.renewal_orders &<br/>payments.renewal_invoices"]
        AUD["AuditSaveChangesInterceptor -> ops.audit_entries<br/>+ IExceptionTicketService -> ops.exception_tickets"]
        DOC["IDocumentAttachmentRecorder -> AzureBlobStorageService"]
        SFTP["atmoz/sftp (infra/docker-compose.yml)"]
        UI["Angular 22: /renewals & /ops"]
    end

    subgraph Treasury["Implemented Treasury & Rail Extensions (Slices 5–8)"]
        S5["Slice 5: Card & ACH REST APIs<br/>IPaymentRailAdapter + IWebhookSignatureVerifier<br/>(Tokenized Vault, Auth/Capture, CCD/CTX, R01/R02/R29)"]
        S6["Slice 6: NACHA & Virtual Card SFTP<br/>IBatchFileGenerator + IPgpCryptoService + IBankSftpTransport<br/>(94-char NACHA, BouncyCastle PGP, SHA-256, 2-Stage Ack)"]
        S7["Slice 7: Positive Pay Controls<br/>Outbound Issue/ACH Rules + Inbound Exceptions<br/>(Dual-Control PAY Override + T-15m Fail-Closed RETURN)"]
        S8["Slice 8: BAI2 & 3-Way Cash Reconciliation<br/>AnsiBai2StatementParser + ThreeWayCashReconciliationEngine<br/>(01..99 Validation, <= $25 Variance, Suspense Ledger)"]
    end

    S5 --> RO & AUD & UI
    S6 --> RO & SFTP & AUD & UI
    S7 --> RO & SFTP & AUD & UI
    S8 --> RO & DOC & SFTP & AUD & UI
```

| Slice & Plan File | Status | Key Implemented Components | `payments.*` Schema Delta | Enforced Guardrails |
| :--- | :---: | :--- | :--- | :--- |
| **[Slice 5: Card & ACH REST APIs](../plans/slice-05-card-and-ach-api-rails.md)** | **`[IMPLEMENTED]`** | `IPaymentRailAdapter`, `HmacSha256WebhookVerifier`, `MockCardPaymentRailAdapter`, `MockAchApiRailAdapter`, `CheckPaymentRailStatusConsumer`, `InvoiceFundedConsumer` | `+4` tables (`AddCardAndAchApiRails`) | `NetArchTest` raw-PAN & `HttpClient` rules; `±300s` HMAC replay window; 3-strike micro-deposit lockout |
| **[Slice 6: NACHA & Virtual Card SFTP](../plans/slice-06-nacha-and-virtual-card-sftp.md)** | **`[IMPLEMENTED]`** | `NachaFileGenerator`, `VirtualCardBatchFileGenerator`, `PgpCryptoService`, `SshNetBankSftpTransport`, `DisbursementBatchEndpoints` | `+2` tables (`AddNachaAndVirtualCardBatches`) | `NetArchTest` BouncyCastle/KeyVault isolation; 94-byte ASCII + block-10 padding; atomic `.part` + `.sha256` |
| **[Slice 7: Positive Pay Controls](../plans/slice-07-positive-pay-controls.md)** | **`[IMPLEMENTED]`** | `PositivePayIssueFileGenerator`, `PositivePayDecisionFileGenerator`, `PositivePayEndpoints`, `TimeProvider.System` | `+2` tables (`AddPositivePayControls`) | Dual-control separation of duties (`SEPARATION_OF_DUTIES_VIOLATION`); T-15m fail-closed `AUTO_RETURNED_AT_CUTOFF` |
| **[Slice 8: BAI2 & 3-Way Cash Recon](../plans/slice-08-bai2-three-way-reconciliation.md)** | **`[IMPLEMENTED]`** | `AnsiBai2StatementParser`, `ThreeWayCashReconciliationEngine`, `Bai2ReconciliationEndpoints` | `+5` tables + `cash_reconciliation_status` (`AddBai2AndThreeWayReconciliation`) | Fail-closed `03`/`49`/`98`/`99` validation; `<= \$25.00` `VarianceJournalLine`; Suspense Ledger routing |

### 2.2 Remaining Production-Hardening Gaps (`[PLANNED — Slice 4]`)

1. **MassTransit `AzureServiceBus` Transport Branch (`Host.Api/Program.cs`):** `infra/helm/ip-platform/values.yaml` already passes `Messaging__Transport=AzureServiceBus` and `AzureServiceBus__Namespace`, while `Program.cs` currently wires `x.UsingRabbitMq(...)` unconditionally. Adding the `if (transport == "AzureServiceBus") x.UsingAzureServiceBus(...)` branch is tracked in [Slice 4](../plans/slice-04-e2e-cicd-and-aks.md).
2. **`TenancyDbContext.OutboxMessages` Relay:** `OnboardTenantCommandHandler` writes `TenantOnboardedIntegrationEvent` to `tenancy.outbox_messages`, but `OutboxRelayWorker` currently polls only `Docketing` and `Payments` outbox tables because no downstream consumer subscribes to `TenantOnboardedIntegrationEvent` yet.
3. **Production Key Vault CSI Secret Wiring for Slices 5–8:** Add `PaymentWebhooks--Secrets--card`, `PaymentWebhooks--Secrets--ach`, and OpenPGP bank-exchange key material to `infra/helm/ip-platform/templates/secretproviderclass.yaml` when deploying Slices 5–8 to AKS.
4. **Full Dedicated `tests/E2E/` Acceptance Suite:** Automated *Acme Robotics Inc.* full-lifecycle acceptance suite (covering all 4 Bounded Contexts + Slices 5–8 in one harness) is tracked in [Slice 4](../plans/slice-04-e2e-cicd-and-aks.md).
