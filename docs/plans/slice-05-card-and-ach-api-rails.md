# Vertical Slice Plan — Slice 5 (Credit Card & ACH REST API Rails & HMAC Webhooks)

## Slice ID & BRD Mapping
- **Slice**: `Slice 5: Tokenized Credit Card & Corporate ACH REST API Rails with HMAC-SHA256 Webhook Reconciliation`
- **BRD IDs**: `BR-01, BR-04, BR-05, BR-07, BR-08`
- **Technical Specification Reference**: [SPEC-payment-rails-and-reconciliation.md](../architecture/SPEC-payment-rails-and-reconciliation.md) (§1.1, §1.3, §1.5)
- **As-Built Baseline Reference**: [LLD-core-system.md](../architecture/LLD-core-system.md)
- **Status**: **COMPLETED** (`01-planner` -> `02-builder` -> `03-reviewer` -> `04-qa` -> `05-deployer`).

## 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/TenantPaymentInstrument.cs`: Manages tokenized `CARD` (`pm_cc_*`) and `BANK_ACH` (`ba_tok_*`) instruments; tracks verification lifecycle (`UNVERIFIED` -> `MICRO_DEPOSITS_SENT` -> `VERIFIED` -> `VERIFICATION_LOCKED` | `DEBIT_FILTER_BLOCKED` | `INVALIDATED`) with 3-strike micro-deposit lockout.
  - `Aggregates/PaymentInstruction.cs` + `Entities/PaymentRailAttempt.cs`: Tracks inbound invoice collection and outbound API disbursements across states `CREATED` -> `AUTHORIZING` -> `AUTHORIZED` -> `CAPTURING` -> `CAPTURED` (Card) and `QUEUED` -> `ACCEPTED_BY_ODFI` -> `SETTLED_PROVISIONAL` -> `FINALIZED` | `RETURNED` (ACH), plus `AWAITING_GATEWAY_CONFIRMATION` and `DISPUTED`.
- **Value Objects** (`ValueObjects/`):
  - `AbaRoutingSummary.cs` (validates 9-digit ABA mod-10 checksum during tokenization, stores only masked `****1234` + bank name), `AchSecCode.cs` (enforces B2B `CCD` or `CTX` only—rejects consumer `PPD`/`WEB`), `AchReturnReason.cs` (`R01`, `R02`, `R03`, `R04`, `R10`, `R29`, and NOC `C01`–`C03`).
- **Invariants / Rules Enforced**:
  - Zero raw PAN/CVV/full bank account numbers accepted (Luhn/13–19-digit PAN guard throws `DomainException("RAW_PAN_FORBIDDEN", 400)`).
  - Golden Rules #1–#5: No capture/debit without `APPROVED` order or issued invoice; `202 Accepted` never marks `FINALIZED`/`CONFIRMED_PAID`; HTTP timeouts enter `AWAITING_GATEWAY_CONFIRMATION` with zero auto-retry; `R29` blocks re-origination immediately; `R01` permits at most 2 controlled retries.

## 2. Application Layer (Use Cases & Ports)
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

## 3. Infrastructure & API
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

## 4. Angular 22 UI
- **Feature Route & Components**:
  - Update `frontend/src/app/features/renewals/renewals-page.component.ts`: Add **Payment Instruments & Funding Status** panel (Signal Form to register tokenized Card or ACH `CCD` bank token, complete 2-amount micro-deposit verification, and view Auth/Capture vs. ACH `SETTLED_PROVISIONAL` badges).
  - Update `frontend/src/app/features/ops/ops-page.component.ts`: Add Card/ACH rail failure-mode toggles (`SOFT_DECLINE`, `CHARGEBACK`, `RETURN_R01`, `RETURN_R29`) and R-code / chargeback evidence resolution actions.
- **Role Access**: `COMPANY_ADMIN` & `FINANCE_APPROVER` (manage payment instruments & initiate funding); `PLATFORM_OPS` (rail exception triage & mock rail mode switcher).

## 5. Verification & Exit Gate
- **Unit Tests** (`IpPlatform.Payments.UnitTests`):
  - ABA mod-10 routing validation, consumer SEC code (`PPD`/`WEB`) rejection, 3-strike micro-deposit lockout, Card Auth->Capture->Dispute transitions, `R01` max-2-retry cap, `R29` zero-retry debit-filter block, HMAC-SHA256 valid/expired-timestamp/tampered-body verification.
- **Integration / Mock Rail Failure Tests** (`IpPlatform.IntegrationTests/SliceFivePaymentRailTests.cs`):
  - Full Card Auth + Capture + HMAC webhook marks `RenewalInvoice` `PAID`; duplicate webhook `provider_event_id` is idempotent; Card `TIMEOUT` triggers read-only status inquiry without double-charging; ACH `R29` webhook opens `CRITICAL` `ExceptionTicket` and blocks re-initiation; cross-tenant instrument access returns `404`.
- **Manual Acceptance Check**:
  - Register an ACH `CCD` instrument in `/renewals`, verify micro-deposits (`32` & `45` cents), fund a renewal, flip `ACH_API` to `RETURN_R29` in `/ops`, trigger webhook simulation, and confirm `CRITICAL` ticket + `ops.audit_entries` trail.
