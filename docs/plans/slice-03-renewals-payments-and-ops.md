# Vertical Slice Plan — Slice 3 (`BR-03` through `BR-08`)

## Slice ID & BRD Mapping
- **Slice**: `Slice 3: Renewals, Finance Approvals, 3 Mock PTOs, Reconciliation, Ops Queue & Renewal Invoicing`
- **BRD IDs**: `BR-03` (Itemized Quotes & Pay/Lapse Decisions), `BR-04` (Finance Approval Gate), `BR-05` (3 Multi-Channel Mock PTOs), `BR-06` (Receipt Matching & Docket Rollover), `BR-07` (Ops Exception Queue), `BR-08` (Separated Renewal Invoicing)
- **Bounded Contexts**:
  - **New**: `Payments` (`payments` PostgreSQL schema)
  - **Extended**: `OpsAudit` (`ops.exception_tickets` table + `ExceptionTicket` aggregate), `Docketing` (`RenewalConfirmedConsumer` for automatic next-window rollover), `BuildingBlocks` (shared integration events, `IFileStorageService`, `IExceptionTicketService`, `IDocumentAttachmentRecorder`, and Transactional Outbox Relay Worker)
- **Status**: **COMPLETED** (all 5 gates passed — see Gate Summary at bottom).

> [!IMPORTANT]
> **Strict Bounded-Context Isolation**: Every cross-module contract (`IFileStorageService`, `IDocumentAttachmentRecorder`, `IExceptionTicketService`, and all integration events) lives in `IpPlatform.BuildingBlocks.Application`. `Payments`, `Docketing`, `Tenancy`, and `OpsAudit` never reference each other directly — verified by `NetArchTest`.

---

## 1. Domain Layer (Pure .NET 11)

### A. `backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`
*(Depends ONLY on `IpPlatform.BuildingBlocks.Domain`; zero external NuGet packages; zero `float`/`double` properties.)*

- `IpPlatform.Modules.Payments.Domain.csproj`
- `Enums/PaymentEnums.cs`
  - `RenewalOrderStatus`: `ESTIMATED`, `INSTRUCTED_PAY`, `INSTRUCTED_LAPSE`, `APPROVED`, `DISPATCHED`, `AWAITING_CONFIRMATION`, `CONFIRMED_PAID`, `EXCEPTION`
  - `RenewalInstructionDecision`: `PAY`, `LAPSE`
  - `PtoChannel`: `API_REST`, `BULK_CSV`, `LOCAL_AGENT`
  - `PtoTransactionStatus`: `SUBMITTED`, `AWAITING_CONFIRMATION`, `CONFIRMED`, `FAILED`, `TIMED_OUT`, `FEE_VARIANCE`
  - `MockPtoMode`: `SUCCESS`, `TIMEOUT`, `HTTP_500`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE`
  - `RenewalInvoiceLineCategory`: `PLATFORM_SERVICE_FEE`, `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`
  - `RenewalInvoiceStatus`: `ISSUED`, `PAID`, `VOID`
  - `ExceptionResolutionAction`: `CONTROLLED_RETRY`, `APPROVE_FEE_VARIANCE`, `MANUAL_RECEIPT`
- `ValueObjects/FeeBreakdown.cs`
  - `Money OfficialPtoFee`, `Money LocalAgentFee`, `Money PlatformServiceFee`, computed `Money Total` (enforces matching currency via `Money` operator `+`).
- `ValueObjects/IdempotencyKey.cs`
  - Immutable `{renewalOrderId:N}:{attempt}` (`attempt >= 1`), max 64 chars. Each Ops controlled retry increments `AttemptNumber` to mint a fresh `IdempotencyKey` (never reuses keys across distinct retries; never mints a new key on timeout!).
- `Services/FeeScheduleCalculator.cs`
  - Deterministic, integer minor-unit `USD` quote calculator by `(assetType, jurisdictionCode, windowLabel)` and channel mapper:
    - `US` → `PtoChannel.BULK_CSV` (USPTO deposit account batch: e.g., `US-3.5YR` PTO `$2,000` + Agent `$0` + Platform `$150`; `US-7.5YR` `$3,760`; `US-11.5YR` `$7,700`; `TM-10YR` `$525`)
    - `EP` / `GB` / `DE` → `PtoChannel.API_REST` (Instant Online PTO: PTO `$1,200` + Agent `$0` + Platform `$150`)
    - `JP` / other foreign jurisdictions → `PtoChannel.LOCAL_AGENT` (Local Agent PTO: PTO `$950` + Agent `$150` + Platform `$150`)
- `Aggregates/RenewalOrder.cs` (`AggregateRoot<Guid>`)
  - Fields: `TenantId`, `DocketEventId`, `AssetId`, `AssetType`, `JurisdictionCode`, `WindowLabel`, `DueDate`, `GraceEndDate`, `Channel`, `QuotedFees` (`FeeBreakdown`), `ActualPtoFee` (`Money?`), `ActualAgentFee` (`Money?`), `Status`, `AttemptCount`, `InstructedByActorId?`, `InstructedAtUtc?`, `ApprovedByActorId?`, `ApprovedAtUtc?`, `ConfirmedReceiptDocumentId?`, `ConfirmedAtUtc?`, `LastExceptionReason?`, `CreatedAtUtc`, `UpdatedAtUtc`.
  - **Enforces the 5 Golden Rules inside Aggregate state-transition methods**:
    - `CreateEstimated(...)`: creates order in `ESTIMATED`.
    - `Instruct(RenewalInstructionDecision decision, string actorId, DateTimeOffset nowUtc)`: only allowed from `ESTIMATED`; transitions to `INSTRUCTED_PAY` or `INSTRUCTED_LAPSE` (`409` otherwise).
    - `Approve(string financeActorId, DateTimeOffset nowUtc)`: **Golden Rule #1** — only allowed from `INSTRUCTED_PAY` (`409` if `ESTIMATED`, `INSTRUCTED_LAPSE`, or already approved).
    - `MarkDispatched(DateTimeOffset nowUtc)`: only allowed from `APPROVED` or after Ops `BeginControlledRetry(...)`; increments `AttemptCount`, returns `IdempotencyKey.Create(Id, AttemptCount)`, transitions to `DISPATCHED`.
    - `MarkAwaitingConfirmation(string? reason, DateTimeOffset nowUtc)`: allowed from `DISPATCHED` (on timeout, async bulk, or pending local agent).
    - `MarkException(string reason, Money? actualPtoFee, Money? actualAgentFee, DateTimeOffset nowUtc)`: allowed from `DISPATCHED` or `AWAITING_CONFIRMATION`.
    - `ConfirmPaid(Guid receiptDocumentId, string externalReceiptRef, Money actualPtoFee, Money actualAgentFee, DateTimeOffset nowUtc)`: **Golden Rule #2** — only allowed from `DISPATCHED`, `AWAITING_CONFIRMATION`, or `EXCEPTION` (for Ops manual receipt / approved fee variance), requires non-empty `receiptDocumentId` and `externalReceiptRef`. Never callable from `APPROVED` or `ESTIMATED`. Raises `RenewalConfirmedDomainEvent`.
    - `PrepareControlledRetry(string opsActorId, DateTimeOffset nowUtc)`: only allowed from `EXCEPTION`; transitions to `APPROVED` so next dispatch mints `{orderId}:{AttemptCount + 1}`.
- `Aggregates/PtoTransaction.cs` (`AggregateRoot<Guid>`)
  - Fields: `TenantId`, `RenewalOrderId`, `Channel`, `IdempotencyKey`, `AttemptNumber`, `BatchId?`, `Status`, `ExternalReference?`, `ReceiptDocumentId?`, `ActualPtoFee` (`Money?`), `ActualAgentFee` (`Money?`), `FailureCode?`, `FailureDetail?`, `SubmittedAtUtc`, `ReconciledAtUtc?`.
  - Methods: `CreateSubmitted(...)`, `MarkAwaitingConfirmation(...)`, `MarkTimedOut(...)`, `MarkFeeVariance(...)`, `MarkFailed(...)`, `MarkConfirmed(externalRef, receiptDocumentId, actualPtoFee, actualAgentFee, nowUtc)`.
- `Aggregates/RenewalInvoice.cs` (`AggregateRoot<Guid>`) + `Entities/RenewalInvoiceLineItem.cs`
  - **Golden Rule #5 (Honest Accounting)**: `InvoiceType = "RENEWAL"` with separate line items for `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE` (when > 0), and `PLATFORM_SERVICE_FEE`. Computed `TotalAmount` equals exact sum of line items using `Money` `+`.
- `Events/PaymentDomainEvents.cs`

### B. `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Domain/`
- `Enums/OpsEnums.cs` — `SlaPriority` (`CRITICAL`, `HIGH`, `MEDIUM`, `LOW`), `ExceptionStatus` (`OPEN`, `RESOLVED`), `ExceptionCategory` (`PAYMENT_TIMEOUT`, `HTTP_ERROR`, `INSUFFICIENT_FUNDS`, `PARTIAL_BATCH_FAILURE`, `FEE_VARIANCE`, `AGENT_DELAY`).
- `ValueObjects/SlaPriorityCalculator.cs` — deterministic urgency calculation from `daysUntilDue`: `<= 7` → `CRITICAL`, `<= 30` → `HIGH`, `<= 60` → `MEDIUM`, `> 60` → `LOW`.
- `Aggregates/ExceptionTicket.cs` (`AggregateRoot<Guid>`) — `TenantId`, `RenewalOrderId`, `PtoTransactionId?`, `Channel`, `Category`, `Priority`, `DueDate`, `Status` (`OPEN` → `RESOLVED`), `Summary`, `Detail`, `ResolutionAction?`, `ResolutionNotes?`, `ResolvedByActorId?`, `ResolvedAtUtc?`, `CreatedAtUtc`.
  - `Resolve(string action, string? notes, string actorId, DateTimeOffset nowUtc)` rejects double resolution (`409`).

### C. `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Domain/`
- Extend `DeterministicDeadlineCalculator.cs` with `CalculateNextWindow(IpAsset asset, string completedWindowLabel, DateOnly completedDueDate, DateTimeOffset nowUtc)` so `CONFIRMED_PAID` automatically schedules the next `UNVERIFIED` renewal window (`EP-YR-04` → `EP-YR-05`, `TM-10YR` → `TM-20YR`, `US-3.5YR` → `US-7.5YR` → `US-11.5YR` if not already present, generic annual `N` → `N+1`).

---

## 2. Application Layer (Use Cases, Ports & Messaging)

### A. Shared Contracts in `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Application/`
- Promote `IFileStorageService` (`StoredBlobResult`, `DownloadedBlobResult`) from `Docketing.Application.Ports` into `BuildingBlocks.Application.Abstractions/IFileStorageService.cs` so both `Docketing` and `Payments` share blob storage cleanly without cross-module coupling.
- `Abstractions/IDocumentAttachmentRecorder.cs` — implemented by `Docketing.Infrastructure` so `Payments` can register official Receipt PDFs (`ownerType = "PTO_TRANSACTION"`, `ownerId = ptoTransactionId`) in `docketing.document_attachments` and serve them through `GET /api/v1/documents/{id}/download` with full `tenant_id` isolation.
- `Abstractions/IExceptionTicketService.cs` — implemented by `OpsAudit.Infrastructure` to create/fetch/resolve `ops.exception_tickets` without `Payments` referencing `OpsAudit`.
- `IntegrationEvents/PlatformIntegrationEvents.cs` (shared MassTransit message contracts):
  - `DocketEventVerifiedIntegrationEvent` (moved here from `Docketing.Application`, published by `Docketing`, consumed by `Payments`)
  - `RenewalApprovedIntegrationEvent` (published by `Payments` outbox → consumed on `renewals-dispatch` queue)
  - `CheckPtoStatusIntegrationEvent` (published by `Payments` on `TIMEOUT` — status check only, NEVER re-submits payment!)
  - `RenewalConfirmedIntegrationEvent` (published by `Payments` outbox on `CONFIRMED_PAID` → consumed by `Docketing` for automatic next-window rollover)
  - `PaymentExceptionRaisedIntegrationEvent` (published by `Payments` outbox when exception occurs → consumed by `OpsAudit` for audit/notification parity)

### B. `backend/src/Modules/Payments/IpPlatform.Modules.Payments.Application/`
- `IpPlatform.Modules.Payments.Application.csproj` + `PaymentsApplicationMarker.cs`
- `Ports/IPtoPaymentGateway.cs`
  ```csharp
  public interface IPtoPaymentGateway
  {
      PtoChannel Channel { get; }
      Task<PtoSubmissionResult> SubmitPaymentAsync(PtoPaymentRequest request, CancellationToken ct = default);
      Task<PtoStatusCheckResult> CheckStatusAsync(string idempotencyKey, CancellationToken ct = default);
      Task<PtoReceiptResult?> FetchReceiptAsync(string externalRef, CancellationToken ct = default);
  }

  public interface IBulkPtoBatchGateway : IPtoPaymentGateway
  {
      Task<IReadOnlyList<PtoSubmissionResult>> SubmitBatchAsync(
          IReadOnlyList<PtoPaymentRequest> requests,
          CancellationToken ct = default);
  }

  public interface IPtoGatewayResolver
  {
      IPtoPaymentGateway Resolve(PtoChannel channel);
      IBulkPtoBatchGateway ResolveBulk();
  }

  public interface IMockPtoModeStore
  {
      MockPtoMode GetMode(PtoChannel channel);
      void SetMode(PtoChannel channel, MockPtoMode mode);
      IReadOnlyDictionary<PtoChannel, MockPtoMode> GetAllModes();
  }
  ```
- `Ports/PaymentPorts.cs` — `IRenewalOrderRepository`, `IPtoTransactionRepository`, `IRenewalInvoiceRepository`, `IPaymentsUnitOfWork : IUnitOfWork, IOutboxWriter`.
- `Dtos/PaymentDtos.cs` — `RenewalOrderDto`, `PtoTransactionDto`, `RenewalInvoiceDto`, `RenewalInvoiceLineItemDto`, `MockPtoModeDto`, `BulkDispatchResultDto`, `ResolveExceptionResultDto`.
- **Commands & Queries (MediatR)**:
  - `CreateRenewalOrderFromDocketCommand` (invoked by `DocketEventVerifiedConsumer` — idempotent on `(tenant_id, docket_event_id)`).
  - `InstructRenewalCommand` (`IP_MANAGER` only → `403` otherwise): records `PAY` or `LAPSE`.
  - `ApproveRenewalCommand` (`FINANCE_APPROVER` only → `403` otherwise; enforces `INSTRUCTED_PAY` → `409` otherwise): approves order and enqueues `RenewalApprovedIntegrationEvent` in `payments.outbox_messages` atomically with `ops.audit_entries`.
  - `DispatchRenewalCommand` (invoked by `RenewalApprovedConsumer` on `renewals-dispatch` queue):
    - Resolves `IPtoPaymentGateway` by channel, creates `PtoTransaction` with `IdempotencyKey`, calls `SubmitPaymentAsync`.
    - `SUCCESS` (with receipt): marks `AWAITING_CONFIRMATION`, then invokes `ReconcileReceiptCommand` to store Receipt PDF and finalize `CONFIRMED_PAID` (**Golden Rule #2**: submission itself never sets `CONFIRMED_PAID`).
    - `TIMEOUT` (**Golden Rule #3**): catches `TimeoutException` / `TimedOut`, marks `AWAITING_CONFIRMATION`, creates Ops `ExceptionTicket` (`PAYMENT_TIMEOUT`), enqueues `CheckPtoStatusIntegrationEvent` — **zero re-submission**.
    - `INSUFFICIENT_FUNDS` / `HTTP_500` / `PARTIAL_FAIL` / `FEE_VARIANCE`: marks `EXCEPTION` + creates Ops `ExceptionTicket` with `SlaPriority`.
    - `PENDING_AGENT` (`LOCAL_AGENT` awaiting foreign receipt): marks `AWAITING_CONFIRMATION` (or if `FEE_VARIANCE` mode, simulates agent returning an out-of-tolerance FX fee `+$120` → `EXCEPTION` + `FEE_VARIANCE` ticket!).
  - `DispatchBulkBatchCommand` (`PLATFORM_OPS` / `SYSTEM` or triggered via `/api/v1/renewals/bulk/dispatch`): bundles all `APPROVED` `BULK_CSV` orders for a tenant into one CSV batch uploaded to `atmoz/sftp`, handling `SUCCESS`, `INSUFFICIENT_FUNDS`, and `PARTIAL_FAIL` (where `N-1` items reconcile to `CONFIRMED_PAID` and the 1 failed item routes to `EXCEPTION` + Ops queue!).
  - `CheckPtoStatusCommand` (invoked by `CheckPtoStatusConsumer`): calls `CheckStatusAsync(idempotencyKey)` — if PTO confirms settled, reconciles via `ReconcileReceiptCommand`; if still unknown/pending, keeps `AWAITING_CONFIRMATION` with Ops ticket open (NEVER re-submits!).
  - `ReconcileReceiptCommand`: verifies receipt bytes/reference + tolerance check (fee variance > `$25.00` / `2_500` minor units routes to `EXCEPTION` unless Ops explicitly approved variance), stores Receipt PDF via `IFileStorageService` + `IDocumentAttachmentRecorder`, transitions `RenewalOrder` → `CONFIRMED_PAID`, generates itemized `RenewalInvoice`, and enqueues `RenewalConfirmedIntegrationEvent` in `payments.outbox_messages` atomically with `ops.audit_entries`.
  - `ResolveExceptionCommand` (`PLATFORM_OPS` / `OPS_ADMIN` role): resolves an `OPEN` `ExceptionTicket` via one of:
    - `CONTROLLED_RETRY`: transitions `EXCEPTION` → `APPROVED` and enqueues `RenewalApprovedIntegrationEvent` (mints new `IdempotencyKey` `{orderId}:{attempt+1}`).
    - `APPROVE_FEE_VARIANCE`: accepts actual agent fee, triggers `ReconcileReceiptCommand(allowFeeVariance: true)` → `CONFIRMED_PAID` + itemized `RenewalInvoice` reflecting actual pass-through fee.
    - `MANUAL_RECEIPT`: requires existing uploaded `receiptDocumentId` (`POST /api/v1/documents` with `ownerType=PTO_TRANSACTION`) and external receipt ref → triggers `ReconcileReceiptCommand` → `CONFIRMED_PAID`.
  - `ListRenewalsQuery` (all tenant roles, strict `tenant_id` scoping).
  - `ListRenewalInvoicesQuery` (`COMPANY_ADMIN`, `FINANCE_APPROVER`, strict `tenant_id` scoping).

### C. `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Application/`
- `Ports/IExceptionTicketRepository.cs`
- `Dtos/ExceptionTicketDto.cs`
- `Queries/ListExceptions/ListExceptionsQuery.cs` (`PLATFORM_OPS` / `COMPANY_ADMIN`, tenant-scoped or all open tickets for `PLATFORM_OPS` when `X-Tenant-Id` is scoped; sorted by `SlaPriority` then `DueDate ASC`).

---

## 3. Infrastructure & API

### A. Transactional Outbox Relay Worker (`BuildingBlocks.Infrastructure` + `Host.Api`)
- `backend/src/Host.Api/Workers/OutboxRelayWorker.cs` (`BackgroundService`, 500ms polling interval, configurable):
  - Polls unprocessed rows (`processed_at_utc IS NULL`) across `docketing.outbox_messages` and `payments.outbox_messages` (using `IgnoreQueryFilters()` because it is a system background worker, restoring `TenantId` per message), deserializes known `IIntegrationEvent` types (`DocketEventVerifiedIntegrationEvent`, `RenewalApprovedIntegrationEvent`, `CheckPtoStatusIntegrationEvent`, `RenewalConfirmedIntegrationEvent`, `PaymentExceptionRaisedIntegrationEvent`), publishes via `IPublishEndpoint`, and updates `processed_at_utc` (or increments `retry_count` + `error` on failure).
  - Keeps 100% local RabbitMQ ↔ Azure Service Bus parity via MassTransit!

### B. MassTransit Consumers
1. `Payments.Infrastructure/Messaging/DocketEventVerifiedConsumer.cs` — consumes `DocketEventVerifiedIntegrationEvent` → dispatches `CreateRenewalOrderFromDocketCommand`.
2. `Payments.Infrastructure/Messaging/RenewalApprovedConsumer.cs` — bound explicitly to queue **`renewals-dispatch`** (matches KEDA `ScaledObject` in `infra/helm/ip-platform/templates/keda-scaledobject.yaml`) → dispatches `DispatchRenewalCommand`.
3. `Payments.Infrastructure/Messaging/CheckPtoStatusConsumer.cs` — consumes `CheckPtoStatusIntegrationEvent` → dispatches `CheckPtoStatusCommand` (read-only status check; never re-submits).
4. `Docketing.Infrastructure/Messaging/RenewalConfirmedConsumer.cs` — consumes `RenewalConfirmedIntegrationEvent` → creates the next `UNVERIFIED` `DocketEvent` window via `DeterministicDeadlineCalculator.CalculateNextWindow(...)` (idempotent on `(tenant_id, asset_id, window_label)`).

### C. 3 Mock PTO Adapters (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Infrastructure/PtoAdapters/`)
- `InMemoryMockPtoModeStore.cs` (thread-safe `ConcurrentDictionary<PtoChannel, MockPtoMode>`, defaults to `SUCCESS`).
- `MockReceiptPdfGenerator.cs` — generates a valid deterministic `%PDF-1.4` receipt document containing order ID, official number, channel, external reference, and amount breakdown.
- `MockApiPtoAdapter.cs` (`PtoChannel.API_REST`):
  - `SUCCESS`: returns sync confirmation + deterministic receipt bytes.
  - `TIMEOUT`: simulates gateway timeout (`TimeoutException` / `TimedOut`), records idempotency key in internal ledger as ambiguous so `CheckStatusAsync` reports `PENDING_MANUAL_REVIEW` (never double-charges).
  - `HTTP_500`: returns transient server error → `EXCEPTION`.
- `MockBulkPtoAdapter.cs` (`PtoChannel.BULK_CSV`, uses `SSH.NET` (`Renci.SshNet`) against `atmoz/sftp` on `localhost:2222`, `/upload`):
  - Writes real CSV batch file (`batch_{batchId}.csv` with header `idempotency_key,tenant_id,asset_id,window_label,amount_minor_units,currency`) to `atmoz/sftp`.
  - `SUCCESS`: all items in batch confirmed + receipt PDFs generated.
  - `INSUFFICIENT_FUNDS`: deposit account rejected (`INSUFFICIENT_FUNDS`) → all items transition to `EXCEPTION` + Ops ticket.
  - `PARTIAL_FAIL`: for batch size `N > 1`, items `0..N-2` return `CONFIRMED` receipts while item `N-1` fails (`BATCH_ITEM_REJECTED` → `EXCEPTION` + Ops ticket). For single item (`N == 1`), item fails with `BATCH_ITEM_REJECTED` so single-order tests can also trigger it cleanly.
- `MockAgentPtoAdapter.cs` (`PtoChannel.LOCAL_AGENT`):
  - `SUCCESS`: creates agent confirmation + receipt PDF matching quoted fees.
  - `FEE_VARIANCE`: agent reports actual fee `QuotedPtoFee + $120.00 (12_000 minor units)` due to FX movement (exceeds `$25.00` tolerance) → transitions to `EXCEPTION` + `FEE_VARIANCE` Ops ticket awaiting Ops approval or manual Receipt PDF upload.
- `PtoGatewayResolver.cs` — implements `IPtoGatewayResolver`.

### D. EF Core 11 Schemas & Migrations
1. **New migration `InitialPayments`** (`payments` schema, `PaymentsDbContext` with fail-closed `HasQueryFilter` on all 5 tables):

| Table | Columns & Types | Constraints / Indexes |
|---|---|---|
| `payments.renewal_orders` | `id` (`uuid` PK), `tenant_id` (`uuid`), `docket_event_id` (`uuid`), `asset_id` (`uuid`), `asset_type` (`varchar(24)`), `jurisdiction_code` (`char(2)`), `window_label` (`varchar(40)`), `due_date` (`date`), `grace_end_date` (`date`), `channel` (`varchar(24)`), `quoted_pto_minor_units` (`bigint`), `quoted_agent_minor_units` (`bigint`), `quoted_service_minor_units` (`bigint`), `currency` (`char(3)`), `actual_pto_minor_units` (`bigint` NULL), `actual_agent_minor_units` (`bigint` NULL), `status` (`varchar(32)`), `attempt_count` (`int`), `instructed_by_actor_id` (`varchar(120)` NULL), `instructed_at_utc` (`timestamptz` NULL), `approved_by_actor_id` (`varchar(120)` NULL), `approved_at_utc` (`timestamptz` NULL), `confirmed_receipt_document_id` (`uuid` NULL), `confirmed_at_utc` (`timestamptz` NULL), `last_exception_reason` (`varchar(500)` NULL), `created_at_utc` (`timestamptz`), `updated_at_utc` (`timestamptz`) | `ix_renewal_orders_tenant_id`; `ux_renewal_orders_tenant_docket_event` UNIQUE `(tenant_id, docket_event_id)`; `ck_renewal_orders_fees_non_negative` |
| `payments.pto_transactions` | `id` (`uuid` PK), `tenant_id` (`uuid`), `renewal_order_id` (`uuid` FK → `renewal_orders.id`), `channel` (`varchar(24)`), `idempotency_key` (`varchar(64)`), `attempt_number` (`int`), `batch_id` (`varchar(64)` NULL), `status` (`varchar(32)`), `external_reference` (`varchar(120)` NULL), `receipt_document_id` (`uuid` NULL), `actual_pto_minor_units` (`bigint` NULL), `actual_agent_minor_units` (`bigint` NULL), `currency` (`char(3)`), `failure_code` (`varchar(64)` NULL), `failure_detail` (`varchar(500)` NULL), `submitted_at_utc` (`timestamptz`), `reconciled_at_utc` (`timestamptz` NULL) | `ix_pto_transactions_tenant_id`; `ix_pto_transactions_order_id`; `ux_pto_transactions_idempotency_key` UNIQUE `(tenant_id, idempotency_key)`; `ck_pto_transactions_attempt_positive` |
| `payments.renewal_invoices` | `id` (`uuid` PK), `tenant_id` (`uuid`), `renewal_order_id` (`uuid` FK → `renewal_orders.id`), `invoice_number` (`varchar(40)`), `invoice_type` (`varchar(24)` = `'RENEWAL'`), `status` (`varchar(24)`), `total_amount_minor_units` (`bigint`), `currency` (`char(3)`), `issued_at_utc` (`timestamptz`), `due_at_utc` (`timestamptz`) | `ix_renewal_invoices_tenant_id`; `ux_renewal_invoices_number` UNIQUE `(invoice_number)`; `ux_renewal_invoices_order` UNIQUE `(tenant_id, renewal_order_id)`; `ck_renewal_invoices_total_non_negative` |
| `payments.renewal_invoice_line_items` | `id` (`uuid` PK), `tenant_id` (`uuid`), `invoice_id` (`uuid` FK → `renewal_invoices.id` CASCADE), `category` (`varchar(40)`), `description` (`varchar(300)`), `quantity` (`int`), `unit_amount_minor_units` (`bigint`), `currency` (`char(3)`), `line_total_minor_units` (`bigint`), `line_total_currency` (`char(3)`) | `ix_renewal_invoice_line_items_tenant_id`; `ix_renewal_invoice_line_items_invoice_id`; `ck_renewal_invoice_line_items_non_negative` |
| `payments.outbox_messages` | `id` (`uuid` PK), `tenant_id` (`uuid`), `event_type` (`varchar(200)`), `payload_json` (`jsonb`), `occurred_at_utc` (`timestamptz`), `processed_at_utc` (`timestamptz` NULL), `retry_count` (`int` DEFAULT 0), `error` (`text` NULL) | `ix_payments_outbox_tenant_id`; partial index `ix_payments_outbox_unprocessed` |

2. **New migration `AddExceptionTickets`** (`ops` schema, `OpsAuditDbContext`):

| Table | Columns & Types | Constraints / Indexes |
|---|---|---|
| `ops.exception_tickets` | `id` (`uuid` PK), `tenant_id` (`uuid`), `renewal_order_id` (`uuid`), `pto_transaction_id` (`uuid` NULL), `channel` (`varchar(24)`), `category` (`varchar(40)`), `priority` (`varchar(16)`), `due_date` (`date`), `status` (`varchar(24)`), `summary` (`varchar(250)`), `detail` (`varchar(1000)`), `resolution_action` (`varchar(40)` NULL), `resolution_notes` (`varchar(500)` NULL), `resolved_by_actor_id` (`varchar(120)` NULL), `resolved_at_utc` (`timestamptz` NULL), `created_at_utc` (`timestamptz`) | `ix_exception_tickets_tenant_id`; `ix_exception_tickets_status_priority` `(status, priority, due_date)` |

### E. REST Endpoints (`backend/src/Host.Api/Endpoints/`)
- `PaymentsEndpoints.cs`:
  - `GET /api/v1/renewals` (All tenant roles) → `200 OK` (`RenewalOrderDto[]` with itemized `FeeBreakdown`, status, transactions, and Receipt PDF ID)
  - `POST /api/v1/renewals/{id}/instruct` (`IP_MANAGER`) → body `{ decision: "PAY" | "LAPSE" }` → `200 OK`
  - `POST /api/v1/renewals/{id}/approve` (`FINANCE_APPROVER`) → `200 OK` (enqueues dispatch via Outbox)
  - `POST /api/v1/renewals/bulk/dispatch` (`PLATFORM_OPS` / `FINANCE_APPROVER` / `SYSTEM`) → dispatches pending `APPROVED` `BULK_CSV` orders as one CSV SFTP batch → `200 OK` (`BulkDispatchResultDto`)
  - `GET /api/v1/ops/exceptions` (`PLATFORM_OPS` / `OPS_ADMIN` / `COMPANY_ADMIN`) → `200 OK` (`ExceptionTicketDto[]`)
  - `POST /api/v1/ops/exceptions/{id}/resolve` (`PLATFORM_OPS` / `OPS_ADMIN`) → body `{ action: "CONTROLLED_RETRY" | "APPROVE_FEE_VARIANCE" | "MANUAL_RECEIPT", receiptDocumentId?, externalReceiptRef?, notes? }` → `200 OK` (`ResolveExceptionResultDto`)
  - `GET /api/v1/mocks/pto/modes` & `POST /api/v1/mocks/pto/{channel}/mode` (`PLATFORM_OPS` / `OPS_ADMIN` / `SYSTEM` / dev QA) → toggles `simulate_mode` (`SUCCESS`, `TIMEOUT`, `HTTP_500`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE`)
- Updated `TenancyEndpoints.cs` (`GET /api/v1/invoices`):
  - Queries `Tenancy` (`SOFTWARE`) and `Payments` (`RENEWAL`) via MediatR from `Host.Api` (composition root) and merges/filters by `?type=SOFTWARE|RENEWAL`, preserving strict `tenant_id` isolation and separated pass-through vs. platform service revenue line items (`BR-08`).
- Configuration (`appsettings.json`): add `Sftp` section (`Host: localhost`, `Port: 2222`, `Username: pto_bulk`, `Password: pto_local_pass`, `UploadDirectory: /upload`).

---

## 4. Angular 22 UI

### Files
- `frontend/src/app/core/models/payments.models.ts` — strict TypeScript DTOs (`RenewalOrderDto`, `PtoTransactionDto`, `ExceptionTicketDto`, `MockPtoMode`, `PtoChannel`, `ExceptionResolutionAction`).
- `frontend/src/app/core/services/payments-api.service.ts` — typed `HttpClient` calls for renewals, instruct, approve, bulk dispatch, exceptions, resolve, and mock PTO mode toggles.
- `frontend/src/app/features/renewals/`:
  - `renewals.routes.ts` (`/renewals`)
  - `renewals-page.component.ts` — Standalone Component using Signals + `MoneyPipe`:
    - Displays each `RenewalOrder` with itemized quote breakdown (**Official PTO Fee** + **Local Agent Fee** + **Platform Service Fee** = **Total**), current state badge (`ESTIMATED`, `INSTRUCTED_PAY`, `APPROVED`, `DISPATCHED`, `AWAITING_CONFIRMATION`, `CONFIRMED_PAID`, `EXCEPTION`), PTO channel badge, and **Download Receipt PDF** button (reuses `DocketingApiService.downloadDocument` with tenant headers!).
    - **`Pay` / `Let Lapse` buttons** enabled only for `IP_MANAGER` on `ESTIMATED` orders.
    - **`Approve Payment` button** enabled only for `FINANCE_APPROVER` on `INSTRUCTED_PAY` orders (with explicit Golden Rule notice).
    - **Separated Invoices panel**: filter tabs (`All`, `SOFTWARE`, `RENEWAL`) showing pass-through vs. platform revenue breakdown via `MoneyPipe`.
- `frontend/src/app/features/ops/`:
  - `ops.routes.ts` (`/ops`)
  - `ops-page.component.ts` — Standalone Component using Signals + **Signal Forms** (`@angular/forms/signals`):
    - **Mock PTO Failure Simulator panel**: mode selectors for `API_REST` (`SUCCESS`, `TIMEOUT`, `HTTP_500`), `BULK_CSV` (`SUCCESS`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`), and `LOCAL_AGENT` (`SUCCESS`, `FEE_VARIANCE`) plus a **"Dispatch Bulk CSV Batch"** button.
    - **Exception Queue table**: sorted by `SlaPriority` (`CRITICAL` / `HIGH` / `MEDIUM` / `LOW`) and due date, with resolution form supporting **Controlled Retry**, **Approve Fee Variance**, and **Attach Manual Receipt PDF** (uploads PDF via `POST /api/v1/documents` with `ownerType: 'PTO_TRANSACTION'` then resolves ticket).
- Update `frontend/src/app/app.routes.ts` & `frontend/src/app/app.ts` — add `/renewals` and `/ops` links to the top navigation bar.

### Role Access
- `IP_MANAGER`: Pay / Let Lapse decisions (`POST /api/v1/renewals/{id}/instruct`) + Receipt PDF download.
- `FINANCE_APPROVER`: Approve payments (`POST /api/v1/renewals/{id}/approve`) + view `SOFTWARE` & `RENEWAL` invoices + Receipt PDF download.
- `PLATFORM_OPS` (and `OPS_ADMIN` if aliased): Ops Exception Queue resolution, Bulk CSV dispatch, and Mock PTO mode toggles.

---

## 5. Verification & Exit Gate

### A. Unit Tests (`backend/tests/IpPlatform.Payments.UnitTests/`)
- `RenewalOrderStateMachineTests.cs`:
  - Rejects `Approve` from `ESTIMATED` or `INSTRUCTED_LAPSE` (Golden Rule #1).
  - Rejects `ConfirmPaid` without receipt document ID / external reference or directly from `APPROVED` (Golden Rule #2).
  - Verifies `IdempotencyKey` increments ONLY on `PrepareControlledRetry` (`{id}:1` → `{id}:2`), never on timeout (Golden Rule #3).
  - Verifies `RenewalInvoice` strictly separates `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE` and sums via `Money` integer minor units (Golden Rule #5).
- `FeeScheduleAndSlaTests.cs`:
  - Deterministic quotes across `US`, `EP`, `JP`, and Trademarks.
  - `SlaPriorityCalculator` thresholds (`CRITICAL <= 7d`, `HIGH <= 30d`, `MEDIUM <= 60d`, `LOW > 60d`).
- `DocketingRolloverUnitTests.cs` (in `IpPlatform.Docketing.UnitTests`):
  - `CalculateNextWindow` rolls `EP-YR-04` → `EP-YR-05` and `TM-10YR` → `TM-20YR` with weekend rollover.

### B. `NetArchTest` Fitness Tests (`backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs`)
Add `PaymentsDomain`, `PaymentsApplication`, `PaymentsInfrastructure`:
- `Payments.Domain` has zero external/framework/outer deps (`EF Core`, `Npgsql`, `MassTransit`, `Renci.SshNet`, `Azure.Storage.Blobs`, etc.).
- `Payments.Application` has zero `Infrastructure` or `Host.Api` deps.
- Mutual module isolation: `Payments` does NOT depend on `Tenancy`, `Docketing`, or `OpsAudit` (and none of them depend on `Payments`).
- `Payments.Domain` and `Payments.Application` expose zero `float`/`double` properties.

### C. Testcontainers Integration & Mock PTO Failure-Mode Tests (`backend/tests/IpPlatform.IntegrationTests/`)
- Extend `IntegrationTestFixture` with **`atmoz/sftp:latest`** Testcontainer (`SftpHost`, `SftpPort`, `pto_bulk`/`pto_local_pass`, `/upload`) alongside PostgreSQL 16 + RabbitMQ 3 + Azurite.
- `SliceThreeIntegrationTests.cs`:
  1. **End-to-End Happy Path (`API_REST` `SUCCESS`)**: Verify EP `DocketEvent` → Outbox/MassTransit creates `ESTIMATED` `RenewalOrder` → `IP_MANAGER` clicks `PAY` → `FINANCE_APPROVER` clicks `APPROVE` → Outbox/MassTransit dispatches to `MockApiPtoAdapter` → Receipt PDF stored in Azurite & downloadable via `GET /api/v1/documents/{id}/download` → `CONFIRMED_PAID` → next `EP-YR-XX` `UNVERIFIED` `DocketEvent` rolled over automatically → itemized `RENEWAL` invoice visible in `GET /api/v1/invoices?type=RENEWAL` separate from `SOFTWARE` invoice.
  2. **Golden Rule #1 (Finance Gate)**: `POST /api/v1/renewals/{id}/approve` returns `403` for `IP_MANAGER` and `409` if order is still `ESTIMATED` or `INSTRUCTED_LAPSE`.
  3. **Mock-API-PTO `TIMEOUT` Safety (Golden Rule #3)**: Set `API_REST` mode to `TIMEOUT` → approve order → assert order transitions to `AWAITING_CONFIRMATION` (NOT `CONFIRMED_PAID`), **exactly 1** `pto_transactions` row exists (zero auto-retry / zero duplicate payment), `CheckPtoStatus` runs without re-submitting, and an `OPEN` `PAYMENT_TIMEOUT` `ExceptionTicket` appears in `ops.exception_tickets`.
  4. **Mock-Bulk-PTO `PARTIAL_FAIL` + `INSUFFICIENT_FUNDS` (real `atmoz/sftp`)**:
     - Approve 5 US Patent renewals → set `BULK_CSV` mode to `PARTIAL_FAIL` → trigger bulk dispatch → assert CSV file written to `atmoz/sftp` `/upload`, **4 of 5** orders reach `CONFIRMED_PAID` with Receipt PDFs & `RENEWAL` invoices, and **1 of 5** routes to `EXCEPTION` + `PARTIAL_BATCH_FAILURE` Ops ticket.
     - Verify `INSUFFICIENT_FUNDS` routes order to `EXCEPTION` + Ops ticket, and Ops `CONTROLLED_RETRY` after switching mode to `SUCCESS` mints attempt `2` (`{orderId}:2`) and completes to `CONFIRMED_PAID`.
  5. **Mock-Agent-PTO `FEE_VARIANCE` + Manual Receipt Resolution**: Set `LOCAL_AGENT` mode to `FEE_VARIANCE` → approve JP patent renewal → assert `EXCEPTION` + `FEE_VARIANCE` Ops ticket → Ops resolves via `APPROVE_FEE_VARIANCE` (and separate test via `MANUAL_RECEIPT` with uploaded PDF) → transitions to `CONFIRMED_PAID` + `RENEWAL` invoice reflecting actual pass-through fee.
  6. **Cross-Tenant Isolation**: Tenant B cannot view Tenant A's renewals, instruct/approve them, download Receipt PDFs (`404`), or view Tenant A's `RENEWAL` invoices.

### D. Frontend Tests & Build
- `frontend/src/app/features/renewals/renewals-page.component.spec.ts` & `frontend/src/app/features/ops/ops-page.component.spec.ts`.
- `npm test -- --watch=false && npm run build`.

### E. Deployer & Docs (`05-deployer`)
- Verify `infra/docker-compose.yml` (`postgres`, `rabbitmq`, `azurite`, `atmoz/sftp`), Helm KEDA `renewals-dispatch` queue alignment, and zero hardcoded secrets.
- Update `README.md` with Slice 3 routes (`/renewals`, `/ops`), new endpoints, SFTP configuration, and updated test counts.

---

### Gate Summary (Executed 2026-12-25)
| Gate | Status | Evidence |
|---|---|---|
| `01-planner` | **PASS** | Plan approved by user |
| `02-builder` | **PASS** | `dotnet build IpPlatform.slnx --no-incremental` (21 projects, 0 warnings, 0 errors); `npm run build` succeeded; EF migrations `InitialPayments` & `AddExceptionTickets` generated; `SSH.NET` upgraded to `2026.0.1` (zero CVEs) |
| `03-reviewer` | **APPROVE** | 0 Critical; 1 High caught & fixed (`Program.cs` duplicate MassTransit endpoint for `RenewalApprovedConsumer` replaced with `.Endpoint(e => e.Name = "renewals-dispatch")`); zero forbidden types/patterns |
| `04-qa` | **PASS** | **92/92 passed** (`Docketing.UnitTests`: 14, `Payments.UnitTests`: 10, `Tenancy.UnitTests`: 15, `ArchitectureTests`: 30, `IntegrationTests`: 14 across PostgreSQL+RabbitMQ+Azurite+`atmoz/sftp`, Frontend Vitest: 9). Caught & fixed UUIDv7 timestamp-prefix collision in `RenewalInvoice` invoice numbers (`[^12..]`) |
| `05-deployer` | **READY** | `docker-compose: OK`, KEDA `renewals-dispatch` queue parity verified, zero hardcoded secrets in Helm/TF, `README.md` updated (`terraform`/`helm` CLIs not installed on local host) |
