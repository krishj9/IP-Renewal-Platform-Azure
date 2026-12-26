# Vertical Slice Plan — Slice 8 (BAI2 Parser, 3-Way Cash Reconciliation & Suspense Ledger)

## Slice ID & BRD Mapping
- **Slice**: `Slice 8: ANSI X9 BAI2 Statement Ingestion, Deterministic 3-Way Cash Reconciliation & Suspense Ledger`
- **BRD IDs**: `BR-06, BR-07, BR-08`
- **Technical Specification Reference**: [SPEC-payment-rails-and-reconciliation.md](../architecture/SPEC-payment-rails-and-reconciliation.md) (§2.2)
- **As-Built Baseline Reference**: [LLD-core-system.md](../architecture/LLD-core-system.md)
- **Status**: **COMPLETED** (`01-planner` -> `02-builder` -> `03-reviewer` -> `04-qa` -> `05-deployer`).

## 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/Bai2StatementFile.cs` + `Entities/Bai2AccountSummary.cs` + `Entities/Bai2TransactionLine.cs`: Models parsed `01`/`02`/`03`/`16`/`88`/`49`/`98`/`99` records and enforces trailer balance invariants.
  - `Aggregates/CashReconciliationMatch.cs` + `Entities/VarianceJournalLine.cs`: Records immutable 3-way linkage (`Leg1: RenewalOrder/PaymentInstruction` + `Leg2: Bai2TransactionLine` + `Leg3: ReceiptDocumentId`) across `MATCHED_EXACT_3WAY`, `MATCHED_BATCH_3WAY`, and `MATCHED_WITH_TOLERANCE_VARIANCE`.
  - `Aggregates/SuspenseLedgerEntry.cs`: Tracks `SUSPENSE_UNAPPLIED_CREDIT`, `SUSPENSE_UNEXPLAINED_DEBIT`, and `SUSPENSE_VARIANCE_HOLD` items from `OPEN` -> `ALLOCATED` | `WRITTEN_OFF`.
- **Domain Services**:
  - `Services/ThreeWayCashReconciliationEngine.cs`: Pure deterministic 4-pass matcher (Pass 1 Exact 1:1 `IdempotencyKey`, Pass 2 N:1 `BatchId`, Pass 3 `<= 2_500L` tolerance variance journal, Pass 4 Suspense routing).
- **Invariants / Rules Enforced**:
  - Any `03` (`010 + 100 - 400 != 015`), `49`, `98`, or `99` control-total or record-count discrepancy throws `DomainException("BAI2_CONTROL_TOTAL_MISMATCH", 422)` and rejects the entire file.
  - A `RenewalOrder` cannot transition to treasury-final `CASH_RECONCILED` unless all three legs (`Approved Obligation`, `BAI2 16 Bank Line`, and `Stored Receipt PDF`) are present and balanced (with any `<= 2_500L` fee delta explicitly booked to `VarianceJournalLine`).

## 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/IngestBai2Statement/IngestBai2StatementCommand.cs`
  - `Commands/RunThreeWayCashReconciliation/RunThreeWayCashReconciliationCommand.cs`
  - `Commands/DetectStaleUnsettledDispatches/DetectStaleUnsettledDispatchesCommand.cs`
  - `Commands/ResolveSuspenseEntry/ResolveSuspenseEntryCommand.cs`
  - `Queries/GetCashReconciliationSummary/GetCashReconciliationSummaryQuery.cs` & `Queries/ListSuspenseEntries/ListSuspenseEntriesQuery.cs`
- **Port Interfaces**:
  - `IBai2StatementParser`, `IBai2StatementRepository`, `ICashReconciliationRepository`, `ISuspenseLedgerRepository`.

## 3. Infrastructure & API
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

## 4. Angular 22 UI
- **Feature Route & Components**:
  - Update `frontend/src/app/features/renewals/renewals-page.component.ts`: Show 3-leg verification indicator (`1. Finance Approved` -> `2. PTO Receipt PDF` -> `3. BAI2 Bank Cash Settled`) on each renewal row.
  - Extend `frontend/src/app/features/ops/ops-page.component.ts`: Add **BAI2 Cash Reconciliation & Suspense Ledger** tab showing ingested statement control totals, 3-way matched items, tolerance variances (`MoneyPipe`), and interactive Suspense Entry allocation/resolution Signal Form.
- **Role Access**: `PLATFORM_OPS` & `FINANCE_APPROVER`.

## 5. Verification & Exit Gate
- **Unit Tests**:
  - `AnsiBai2StatementParserTests`: parses multi-line `88` continuations on `03` and `16`; rejects tampered `49`, `98`, or `99` control totals or record counts; rejects `010 + 100 - 400 != 015` ledger imbalance.
  - `ThreeWayCashReconciliationEngineTests`: verifies Pass 1 (`175000 == 175000`), Pass 2 (3-item NACHA batch sum), Pass 3 (`176000` vs `175000` books `+1000` `VarianceJournalLine`), and Pass 4 (`699` `1500` fee + `> 2_500L` variance route to `SuspenseLedgerEntry`).
- **Integration Tests** (`SliceEightBai2ReconciliationTests.cs`):
  - Execute full renewal through PTO receipt (`RECEIPT_VERIFIED_AWAITING_BAI2`) -> drop PGP-encrypted 13-line sample BAI2 statement into `atmoz/sftp:/inbound/bai2` -> run worker -> verify exact match upgrades order to `CASH_RECONCILED`, `+1000` wire fee books `VarianceJournalLine`, unmatched `1500` `699` line opens `SuspenseLedgerEntry` + `ops.exception_tickets`, and duplicate BAI2 re-upload is rejected idempotently.
- **Manual Acceptance Check**:
  - Upload/trigger the sample BAI2 file from `/ops`, inspect the 3-way match badge on `/renewals`, and allocate the \$15.00 (`1500` minor units) bank analysis charge from the Suspense Ledger with full `ops.audit_entries` verification.
