# Vertical Slice Plan — Slice 7 (Positive Pay Outbound Issue & Inbound Cutoff Controls)

## Slice ID & BRD Mapping
- **Slice**: `Slice 7: Check & ACH Positive Pay Issue Transmission, Inbound Exception Polling & Pre-Cutoff Fail-Closed Return`
- **BRD IDs**: `BR-04, BR-07`
- **Technical Specification Reference**: [SPEC-payment-rails-and-reconciliation.md](../architecture/SPEC-payment-rails-and-reconciliation.md) (§2.1)
- **As-Built Baseline Reference**: [LLD-core-system.md](../architecture/LLD-core-system.md)
- **Status**: **COMPLETED** (`01-planner` -> `02-builder` -> `03-reviewer` -> `04-qa` -> `05-deployer`).

## 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/PositivePayIssueRecord.cs`: Tracks authorized `CHECK` drafts (`CheckSerialNumber`, `CanonicalPayeeName`, `ExactAmount`) and `ACH_DEBIT_RULE` allowlist entries (`OriginatingCompanyId`, `MaxSingleDebit`) across `STAGED` -> `TRANSMITTED` -> `MATCHED_PAID` | `VOIDED`.
  - `Aggregates/PositivePayException.cs`: Tracks bank-reported exception items (`PENDING_DECISION` -> `DECIDED_PAY` | `DECIDED_RETURN` | `AUTO_RETURNED_AT_CUTOFF`), enforcing dual-control separation of duties (`DecidedByActorId != CreatedByActorId` on `PAY` overrides) and cutoff-expired rejection.
- **Value Objects**:
  - `BankCutoffWindow.cs` (`CutoffAtUtc`, `AutoDefaultReturnAtUtc = CutoffAtUtc - 15m`, `IsPastAutoDefault(DateTimeOffset nowUtc)`).
- **Invariants / Rules Enforced**:
  - `DecidePay` throws `DomainException("FORBIDDEN_ROLE", 403)` unless caller is `FINANCE_APPROVER` and `nowUtc < CutoffAtUtc`.
  - Unactioned items at `CutoffAtUtc - 15m` fail closed to `AUTO_RETURNED_AT_CUTOFF` (**Golden Rule #1 — No Silent Payments**).

## 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/TransmitPositivePayIssueBatch/TransmitPositivePayIssueBatchCommand.cs`
  - `Commands/IngestPositivePayExceptions/IngestPositivePayExceptionsCommand.cs`
  - `Commands/DecidePositivePayException/DecidePositivePayExceptionCommand.cs`
  - `Commands/EnforcePositivePayCutoffDefaults/EnforcePositivePayCutoffDefaultsCommand.cs`
  - `Queries/ListPositivePayExceptions/ListPositivePayExceptionsQuery.cs`
- **Port Interfaces**:
  - `IPositivePayIssueRepository`, `IPositivePayExceptionRepository`, `IBatchFileGenerator<PositivePayIssueInstruction>`, `IBatchFileGenerator<PositivePayDecisionInstruction>`.

## 3. Infrastructure & API
- **EF Core 11 Migration / Schema** (`AddPositivePayControls` in `payments` schema):
  - `payments.positive_pay_issues` (`id`, `tenant_id`, `renewal_order_id`, `instrument_kind`, `bank_account_masked`, `serial_or_company_id`, `payee_or_originator_name`, `authorized_amount_minor_units`, `currency`, `status`, `transmitted_batch_file`, `issued_at_utc`; unique `ux_positive_pay_issues_serial`).
  - `payments.positive_pay_exceptions` (`id`, `tenant_id`, `positive_pay_issue_id`, `exception_ticket_id`, `bank_item_reference`, `instrument_kind`, `presented_serial_or_company_id`, `presented_payee_name`, `presented_amount_minor_units`, `currency`, `mismatch_reason`, `cutoff_at_utc`, `status`, `decision`, `decided_by_actor_id`, `decision_notes`, `decided_at_utc`; unique `ux_positive_pay_exceptions_bank_ref`).
- **Workers & REST Endpoints**:
  - `PositivePayExceptionIngestionWorker` & `PositivePayCutoffWatchdogWorker` (`TimeProvider`-injected for deterministic testing).
  - `POST /api/v1/payments/positive-pay/issues/transmit`
  - `GET /api/v1/ops/positive-pay/exceptions`
  - `POST /api/v1/ops/positive-pay/exceptions/{id:guid}/decide` (`{ "decision": "PAY" | "RETURN", "notes": "..." }`)

## 4. Angular 22 UI
- **Feature Route & Components**:
  - Add **Positive Pay Cutoff Queue** banner & table in `frontend/src/app/features/ops/ops-page.component.ts` displaying live countdown to bank cutoff (`cutoffAtUtc`), side-by-side comparison of **Issued vs. Presented** (`Amount`, `Payee`, `Serial / ACH Company ID`), and role-gated `Return Item` (`PLATFORM_OPS`/`FINANCE_APPROVER`) vs. `Approve Pay Override` (`FINANCE_APPROVER` only) actions.
- **Role Access**: `PLATFORM_OPS` (`RETURN` only), `FINANCE_APPROVER` (`PAY` or `RETURN`).

## 5. Verification & Exit Gate
- **Unit Tests**:
  - `PLATFORM_OPS` attempting `DecidePay` throws `403`; same-actor creator attempting `DecidePay` throws `409 SEPARATION_OF_DUTIES_VIOLATION`; `FakeTimeProvider` advancing to `CutoffAtUtc - 14m` triggers `AUTO_RETURNED_AT_CUTOFF`.
- **Integration Tests** (`SliceSevenPositivePayTests.cs`):
  - Transmit PGP Positive Pay issue file -> drop inbound bank exception file with altered payee & amount + rogue ACH Company ID -> verify `CRITICAL` `ops.exception_tickets` created -> decide `RETURN` on rogue ACH and advance clock past cutoff on unactioned check -> verify PGP decision file uploaded to `/outbound/positive-pay/decisions/` and immutable `ops.audit_entries` written.
- **Manual Acceptance Check**:
  - Simulate an inbound `UNAUTHORIZED_ACH_COMPANY_ID` Positive Pay exception in `/ops`, verify `PLATFORM_OPS` sees `Approve Pay` disabled while `Return Item` is active, switch to `FINANCE_APPROVER`, submit decision, and verify SFTP decision file output.
