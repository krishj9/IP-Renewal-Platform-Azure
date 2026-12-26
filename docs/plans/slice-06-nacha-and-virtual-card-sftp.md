# Vertical Slice Plan — Slice 6 (NACHA CCD/CTX & Virtual Card Batch SFTP with PGP)

## Slice ID & BRD Mapping
- **Slice**: `Slice 6: 94-Char NACHA (CCD/CTX) & Commercial Virtual Card Batch SFTP Disbursements with PGP & SHA-256`
- **BRD IDs**: `BR-04, BR-05, BR-07`
- **Technical Specification Reference**: [SPEC-payment-rails-and-reconciliation.md](../architecture/SPEC-payment-rails-and-reconciliation.md) (§1.2, §1.4, §1.5)
- **As-Built Baseline Reference**: [LLD-core-system.md](../architecture/LLD-core-system.md)
- **Status**: **COMPLETED** (`01-planner` -> `02-builder` -> `03-reviewer` -> `04-qa` -> `05-deployer`).

## 1. Domain Layer (Pure .NET 11)
- **Aggregates / Entities** (`backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/`):
  - `Aggregates/DisbursementBatch.cs` + `Entities/DisbursementBatchItem.cs`: Models `NACHA_ACH` and `VIRTUAL_CARD` file batches (`ASSEMBLING` -> `GENERATED` -> `UPLOADED_AWAITING_ACK` -> `ACCEPTED_BY_BANK` -> `PARTIALLY_SETTLED` | `SETTLED` | `REJECTED_SYNTAX`).
- **Value Objects**:
  - `NachaTraceNumber.cs` (`{8-digit ODFI}{7-digit sequence}`), `NachaEntryHash.cs` (computes rightmost 10 digits of summed 8-digit RDFI routing prefixes in `checked` `long` arithmetic), `FileIdModifier.cs` (`A`–`Z`, `0`–`9`).
- **Invariants / Rules Enforced**:
  - Every generated NACHA line is verified `Length == 94` ASCII characters and `TotalLines % 10 == 0` before encryption.
  - Batch control total (`long` minor units) must equal exact sum of `APPROVED` child obligations; missing SFTP ack past 45 minutes never triggers automatic file re-upload (**Golden Rule #3**).

## 2. Application Layer (Use Cases & Ports)
- **Commands / Queries (MediatR)**:
  - `Commands/GenerateAndUploadNachaBatch/GenerateAndUploadNachaBatchCommand.cs`
  - `Commands/GenerateAndUploadVirtualCardBatch/GenerateAndUploadVirtualCardBatchCommand.cs`
  - `Commands/IngestBankFunctionalAck/IngestBankFunctionalAckCommand.cs`
  - `Commands/IngestNachaReturnFile/IngestNachaReturnFileCommand.cs`
  - `Commands/IngestVirtualCardSettlementFile/IngestVirtualCardSettlementFileCommand.cs`
  - `Queries/ListDisbursementBatches/ListDisbursementBatchesQuery.cs`
- **Port Interfaces**:
  - `IBatchFileGenerator<NachaEntryInstruction>`, `IBatchFileGenerator<VirtualCardBatchInstruction>`, `IPgpCryptoService`, `IBankSftpTransport`, `IDisbursementBatchRepository`.

## 3. Infrastructure & API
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

## 4. Angular 22 UI
- **Feature Route & Components**:
  - Extend `frontend/src/app/features/ops/ops-page.component.ts` with a **Treasury SFTP Batches** tab listing NACHA (`CCD`/`CTX`) and Virtual Card batches, 10-digit Entry Hash, PGP fingerprint, SHA-256 digest, and one-click buttons to dispatch a batch or simulate inbound bank `ACK` / `R01` return files.
- **Role Access**: `PLATFORM_OPS`, `FINANCE_APPROVER`.

## 5. Verification & Exit Gate
- **Unit Tests**:
  - Every generated NACHA record (`1`, `5`, `6`, `7`, `8`, `9`, and padding `9`s) is strictly 94 bytes; line count is divisible by 10; `8` & `9` Entry Hash wraps properly past 10 digits; `CTX` emits multi-line `705` addenda and 4-digit addenda count in Record `6` cols `55-58`; PGP encrypt->decrypt round-trip verifies signature and rejects tampered ciphertext.
- **Integration / SFTP Tests** (`SliceSixSftpBatchIntegrationTests.cs` with `atmoz/sftp` Testcontainer):
  - Dispatch 3 `APPROVED` orders into a PGP-encrypted NACHA batch -> verify `.ach.pgp` + `.ach.pgp.sha256` exist in SFTP `/outbound/nacha` and plaintext bytes do NOT appear in ciphertext -> drop PGP-signed inbound `99` return (`R02`) for item #2 -> verify item #1 & #3 progress while item #2 transitions to `RETURNED` and opens an isolated `ExceptionTicket`.
- **Manual Acceptance Check**:
  - Cut a NACHA `CCD` batch from `/ops`, inspect `/outbound/nacha/*.ach.pgp` inside `ip-platform-sftp`, simulate a bank `ACK`, and verify status transitions to `ACCEPTED_BY_BANK`.
