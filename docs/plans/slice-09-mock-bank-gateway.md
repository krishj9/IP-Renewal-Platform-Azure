# Vertical Slice Plan — Slice 9 (Standalone Mock Payment Gateway & Bank Simulator)

## Slice ID & BRD Mapping
- **Slice:** `Slice 9 (Phases 9A–9E): Standalone Mock Payment Gateway & Bank Simulator`
- **BRD IDs:** `BR-04, BR-05, BR-06, BR-07, BR-08` (extends `Slices 5–8` from in-process mocks to real out-of-process HTTP + PGP/SFTP parity)
- **Technical Specification References:** [SPEC-payment-rails-and-reconciliation.md](../architecture/SPEC-payment-rails-and-reconciliation.md) · [LLD-core-system.md](../architecture/LLD-core-system.md) · [ip_platform_mvp_sad.md](../ip_platform_mvp_sad.md)
- **Status:** **COMPLETED** (`01-planner` PASS → `02-builder` PASS → `03-reviewer` APPROVE → `04-qa` PASS → `05-deployer` READY).

---

## 1. Domain Layer (Pure .NET 11 — Zero External Dependencies)

Inside `services/mock-bank-gateway/src/MockBank.Domain` (pure `.NET 11` BCL, `TreatWarningsAsErrors=true`, integer minor units only — **zero `float`/`double`**, **zero raw PAN/CVV persistence**):

- **Aggregates / Entities:**
  - `VaultToken`: Simulated PCI-SAQ-A card (`pm_cc_*`) or bank (`ba_tok_*`) token with `BrandOrBank`, `Last4`, `RoutingLast4`, `ExpMonth`, `ExpYear`, `VerificationStatus` (`UNVERIFIED` → `MICRO_DEPOSITS_SENT` → `VERIFIED` | `LOCKED`), and deterministic `MicroDepositAmountsMinorUnits` (`32` & `45` cents).
  - `GatewayCharge`: Credit card transaction lifecycle (`AUTHORIZED` → `CAPTURED` | `VOIDED` | `DECLINED` | `REFUNDED` | `PARTIALLY_REFUNDED`), tracking `IdempotencyKey`, `AuthorizedMinorUnits`, `CapturedMinorUnits`, `RefundedMinorUnits`, `ProcessorFeeMinorUnits`, `Currency`, `NetworkAuthCode`, and `BehaviorApplied`.
  - `AchTransfer`: B2B ACH (`CCD`/`CTX` only) transfer lifecycle (`QUEUED` → `ACCEPTED_BY_ODFI` → `SETTLED` | `RETURNED`), tracking `IdempotencyKey`, `TraceNumber` (15-digit), `Direction` (`DEBIT`/`CREDIT`), `SecCode`, `AmountMinorUnits`, `EffectiveSettlementDate`, and `ReturnCode` (`R01`/`R02`/`R29`).
  - `InboundBatchRecord` + `InboundBatchItem`: Parsed SFTP NACHA (`CCD`/`CTX`) or Virtual Card (`H`/`D`/`T`) batch with `BatchNumber`, `Rail`, `PlaintextSha256`, `CiphertextSha256`, `ValidationStatus` (`ACCEPTED` | `REJECTED_SYNTAX`), `EntryHash`, `ControlTotalMinorUnits`, and per-item disposition (`SETTLED` | `RETURNED_R01` | `RETURNED_R02` | `RETURNED_R29` | `DECLINED`).
  - `PositivePayAuthorizedIssue` & `PositivePaySimulatedException`: Mirrors authorized Check/ACH Debit items ingested from `.ppay` files, tracks simulated suspect presentments, and records final `PAY`/`RETURN` decisions ingested from `.dec` files.
  - `Bai2GeneratedStatement`: Tracks generated ANSI X9.43 BAI2 statement metadata (`FileId`, `AsOfDate`, `OpeningLedgerMinorUnits`, `ClosingLedgerMinorUnits`, `TotalCreditsMinorUnits`, `TotalDebitsMinorUnits`, `FileControlTotalMinorUnits`, `PhysicalRecordCount`, `FileSha256`) and marks settled items as reported so statements stay strictly balanced and non-duplicating.
  - `OutboundWebhookDelivery`: Reliable webhook delivery record (`EventId`, `Provider`, `EventType`, `TargetUrl`, `PayloadJson`, `AttemptCount`, `Status` = `PENDING` | `DELIVERED` | `FAILED`, `NextRetryAtUtc`).
  - `SimulationSetting`: Global + per-rail QA behavior state (`SUCCESS`, `TIMEOUT`, `CARD_DECLINED`, `ACH_R01_NSF`, `PARTIAL_BATCH_FAIL`, `FEE_VARIANCE`) plus configurable latency/variance parameters.
- **Value Objects:**
  - `MinorUnitMoney` (`long AmountMinorUnits`, `string Currency`, checked arithmetic + currency guard).
  - `MockBehaviorMode` enum (`SUCCESS`, `TIMEOUT`, `CARD_DECLINED`, `ACH_R01_NSF`, `PARTIAL_BATCH_FAIL`, `FEE_VARIANCE`).
  - `NachaControlSummary` (94-char line validation, 10-digit mod-`10^10` Entry Hash, blocking factor 10 check).
- **Invariants / Rules Enforced:**
  - **Strict `Idempotency-Key` Deduplication:** Replaying the same `Idempotency-Key` returns the original response (or `409 Conflict` if amount/token differs).
  - **PCI-Safe Tokenization:** Rejects raw 13–19 digit PAN stored in token/metadata fields; only accepts raw PAN ephemerally on `POST /mock-gw/v1/tokens` (never logged, never persisted) and immediately returns an opaque `pm_cc_*` token + `last4`.
  - **B2B ACH Only:** Rejects consumer SEC codes (`PPD`, `WEB`); permits only `CCD` and `CTX` with ABA mod-10 routing validation.
  - **Exact BAI2 Accounting Balance:** `Opening(010) + Credits(100) - Debits(400) == Closing(015)`, plus exact `49`, `98`, and `99` control totals and physical record counts matching `AnsiBai2StatementParser`.
  - **Deterministic Precedence:** Per-request `X-Mock-Behavior` header overrides the global `/mock-gw/admin/mode` setting.

---

## 2. Application Layer (Use Cases & Ports)

Inside `services/mock-bank-gateway/src/MockBank.Application`:

- **Use Cases / Handlers:**
  - **Card API:** `CreateVaultTokenHandler`, `CreateOrAuthorizeChargeHandler`, `CaptureChargeHandler`, `RefundChargeHandler`, `VoidChargeHandler`, `InquireChargeHandler`.
  - **ACH API:** `VerifyBankAccountHandler`, `SubmitAchTransferHandler`, `InquireAchTransferHandler`, `SettlePendingAchTransfersHandler`.
  - **SFTP Batch Processor:** `ProcessInboundNachaFileHandler`, `ProcessInboundVirtualCardBatchHandler`, `PollAndProcessSftpInboxHandler`.
  - **Positive Pay Simulator:** `IngestPositivePayIssueFileHandler`, `TriggerPositivePayExceptionHandler`, `IngestPositivePayDecisionFileHandler`.
  - **BAI2 Generator:** `GenerateAndDropBai2StatementHandler` (aggregates all newly settled API + SFTP + `PAY`-approved Positive Pay items into a valid ANSI X9.43 BAI2 statement, PGP-encrypts/signs it, and drops it atomically with `.sha256` sidecar).
  - **Webhooks:** `EnqueueSignedWebhookHandler` & `DispatchPendingWebhooksHandler` (HMAC-SHA256 `X-Gateway-Timestamp` + `X-Gateway-Signature: v1=<hex>`).
- **Port Interfaces (`MockBank.Application/Ports/`):**
  - `IMockBankStore`, `IBankPgpService`, `ISftpFileClient`, `IPlatformWebhookClient`, `IBai2StatementBuilder`, `INachaFileValidator`.
- **IP Platform (`backend/`) Integration Seams:**
  - `Payments.Infrastructure`: Add `HttpCardPaymentRailAdapter` & `HttpAchApiRailAdapter` (strictly in `Infrastructure` to keep `Payments.Application` free of `HttpClient`), switched via `PaymentGateway:Mode` (`InMemory` | `Http`) + `PaymentGateway:BaseUrl`; extend `PgpCryptoService` to load configured armored PGP keys (with ephemeral fallback when unconfigured so all existing tests stay green).
  - `Payments.Application`: Extend `ProcessPaymentWebhookCommandHandler` to accept `payment.settled`, `payment.failed`, and `ach.returned` alongside existing `payment_intent.captured`, `charge.dispute.created`, `ach.transfer.settled`, `ach.transfer.returned`, and `ach.transfer.noc`.

---

## 3. Infrastructure, Persistence, REST API, SFTP & Cloud Wiring

- **Folder Structure:** `services/mock-bank-gateway/` (`MockBankGateway.slnx`, `Directory.Build.props`, `Dockerfile`, `.dockerignore`, `src/{MockBank.Domain,MockBank.Application,MockBank.Infrastructure,MockBank.Host}`, `tests/{MockBank.UnitTests,MockBank.IntegrationTests}`).
- **Persistence:** Dedicated **`mock_bank` PostgreSQL 16 schema** (`MockBankDbContext` with `mock_bank.__EFMigrationsHistory`), plus optional **SQLite** provider toggle (`Database:Provider = Postgres | Sqlite`) for lightweight standalone runs.
- **REST Endpoints (`MockBank.Host`, Port `:8090`):**
  - Health: `GET /health/live`, `GET /health/ready`
  - Card: `POST /mock-gw/v1/tokens`, `POST /mock-gw/v1/charges`, `POST /mock-gw/v1/charges/{id}/capture`, `POST /mock-gw/v1/charges/{id}/refund`, `POST /mock-gw/v1/charges/{id}/void`, `GET /mock-gw/v1/charges?idempotency_key=...`
  - ACH: `POST /mock-gw/v1/ach/accounts/verify`, `POST /mock-gw/v1/ach/transfers`, `GET /mock-gw/v1/ach/transfers?idempotency_key=...`
  - Admin QA Control: `GET` / `POST /mock-gw/admin/mode`, `POST /mock-gw/admin/trigger-settlement`, `POST /mock-gw/admin/trigger-positive-pay-exception`, `POST /mock-gw/admin/generate-bai2`, `POST /mock-gw/admin/poll-sftp-now`, `GET /mock-gw/admin/state`, `POST /mock-gw/admin/reset`
- **Background Workers (`MockBank.Host/Workers/`):** `SftpBatchPollingWorker`, `AsyncSettlementWorker`, `WebhookDeliveryWorker`.
- **SFTP Folder Conventions (configurable via `MockBankSftpOptions`):**
  - Default local paths match `SshNetBankSftpTransport` (`/upload/outbound/{nacha,vcard,positive-pay/issues,positive-pay/decisions}` → `/upload/inbound/{nacha/ack,nacha/returns,vcard/settlement,positive-pay/exceptions,bai2}` + `/upload/mock-bank-archive/*`).
  - AKS `sandbox` alias overrides map cleanly to `/inbound`, `/outbound`, `/bai2`, `/positive-pay`.
- **Docker Compose, Local K8s & Helm `sandbox`:**
  - `infra/docker-compose.yml`: Add `mock-bank-gateway` (`:8090`, profile or default with `depends_on: postgres, sftp`).
  - `infra/k8s/local-minikube.yaml`: Add `mock-bank-gateway` Deployment & Service (`:8090`).
  - `infra/helm/ip-platform/`: Add `templates/mock-bank-gateway-deployment.yaml`, `templates/mock-bank-gateway-service.yaml` (strictly guarded by `mockBankGateway.enabled && global.environment == "sandbox"`), and `values-sandbox.yaml` (AKS Workload Identity + Key Vault CSI, zero static secrets).

---

## 4. Angular 22 UI
- Keep existing `/renewals` and `/ops` workflows seamlessly working in both `InMemory` and `Http` gateway modes.

---

## 5. Verification & Exit Gate
- **Unit Tests (`MockBank.UnitTests`):** Idempotency deduplication & conflict detection, PCI PAN rejection, ABA mod-10 & `CCD`/`CTX` enforcement, 94-byte NACHA validator (entry hash + blocking factor 10), ANSI X9.43 BAI2 builder control totals & `88` continuations, HMAC-SHA256 webhook signing, and cross-process BouncyCastle PGP encrypt/sign/decrypt/verify.
- **Architecture Fitness Tests (`IpPlatform.ArchitectureTests`):** All 44 `NetArchTest` rules remain green.
- **End-to-End Integration Tests (`MockBank.IntegrationTests` + `IpPlatform.IntegrationTests`):** Real HTTP + real Testcontainers (`postgres:16-alpine` + `rabbitmq:3-management-alpine` + `azurite` + `atmoz/sftp`) proving:
  1. Credit Card API: Tokenize → Auth → Capture → signed `payment.settled` webhook updates `PaymentInstruction` & `Invoice`; `TIMEOUT` → `AWAITING_GATEWAY_CONFIRMATION` + inquiry recovery; `CARD_DECLINED` → exception ticket.
  2. ACH API & SFTP NACHA: `CCD` transfer → `ACH_R01_NSF` signed `ach.returned` webhook; PGP-encrypted 94-byte NACHA batch → `.ack` + isolated `799R02` return on `PARTIAL_BATCH_FAIL`.
  3. Positive Pay: `.ppay.pgp` issue ingestion → simulated exception drop → Platform Ops `PAY`/`RETURN` `.dec.pgp` decision honored.
  4. BAI2 3-Way Cash Reconciliation: Settled API + SFTP transactions → `/mock-gw/admin/generate-bai2` (`FEE_VARIANCE` + `699` fee) → Platform ingests PGP BAI2 → upgrades renewal to `CASH_RECONCILED`, books `VarianceJournalLine`, opens `SuspenseLedgerEntry`.
- **Deployer Verification:** `docker compose config --quiet`, `helm lint` + `helm template` for `values.yaml` and `values-sandbox.yaml`, zero hardcoded secrets in Helm/Terraform, and updated `README.md` / `docs/guides/00-local-setup-guide.md`.
