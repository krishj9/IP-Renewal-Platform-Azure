# Technical Specification: Payment Rails, Bank Controls & Cash Reconciliation (Planned — Slices 5–8)

> [!NOTE]
> **Reference Architecture Disclaimer:** This repository and documentation describe a **non-commercial educational and reference architecture prototype** modeled on the IP & trademark renewal domain. All Patent & Trademark Office (PTO) integrations, payment processor tokens, SFTP bank feeds, NACHA batches, Positive Pay files, and BAI2 statements are simulated for engineering demonstration. Nothing in this repository is a commercial SaaS product or competitor to businesses operating in the IP management or treasury domains.

---

## Document Scope & Status Legend

This specification defines the **target future-state architecture** for enterprise payment rails (Credit Card & ACH across REST APIs and PGP-encrypted SFTP file transfers), Positive Pay bank controls, and ANSI X9 BAI2 3-way cash reconciliation. **Zero production code exists for these capabilities yet.**

- **As-Built Core System LLD (`Slices 0–3`):** See [LLD-core-system.md](LLD-core-system.md).
- **Executable Vertical-Slice Plans (`Slices 5–8`):**
  - [Slice 5 — Credit Card & ACH REST API Rails & HMAC Webhooks](../plans/slice-05-card-and-ach-api-rails.md)
  - [Slice 6 — NACHA (CCD/CTX) & Virtual Card Batch SFTP Disbursements](../plans/slice-06-nacha-and-virtual-card-sftp.md)
  - [Slice 7 — Positive Pay Outbound Authorization & Inbound Cutoff Controls](../plans/slice-07-positive-pay-controls.md)
  - [Slice 8 — BAI2 Parser, 3-Way Cash Reconciliation & Suspense Ledger](../plans/slice-08-bai2-three-way-reconciliation.md)

| Status Tag | Meaning |
| :--- | :--- |
| **`[IMPLEMENTED]`** | Exists in `backend/`, `frontend/`, or `infra/` today (`Slices 0–3`). |
| **`[PARTIAL / BASELINE]`** | Foundational hook or simplified 2-way baseline exists today and will be extended without breaking Clean Architecture. |
| **`[PLANNED / GAP]`** | Target capability designed in this specification and scheduled into `Slices 5–8`. |

---

## 1. Payment Transactions (Credit Card & ACH — API & File Transfers)

### 1.0 Architectural Context: Where Real Payment Rails Fit in the Modular Monolith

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

### 1.1 Credit Card via REST API (`[PLANNED / GAP]`)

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

### 1.2 Credit Card via File Transfer (Commercial / Virtual Card Batch Settlement) (`[PLANNED / GAP]`)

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

### 1.3 ACH via REST API (`[PLANNED / GAP]`)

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

### 1.4 ACH via SFTP File Transfer (Fixed-Width 94-Character NACHA) (`[PLANNED / GAP]`)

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

### 1.5 Clean Architecture C# Port Interfaces (`[PLANNED / GAP]`)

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

---

## 2. Bank Controls & Cash Reconciliation (Positive Pay & BAI2) (`[PLANNED / GAP]`)

### 2.1 Positive Pay (Check & ACH Debit Protection)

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

### 2.2 BAI2 Bank Statement Ingestion & Deterministic 3-Way Cash Reconciliation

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

---

## 3. Repository Gap Analysis Matrix

### 3.1 As-Built Codebase vs. Target Specification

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
> **Prerequisite Note on `Slice 4`:** `docs/plans/slice-04-e2e-cicd-and-aks.md` already plans End-to-End Acceptance Hardening, CI/CD, MassTransit `AzureServiceBus` config switching in `Program.cs`, and `TenancyDbContext.OutboxMessages` relay. The four vertical-slice plans (**Slices 5–8**) are stored individually in `docs/plans/` and follow `.agents/skills/01-planner/references/task-template.md`.

---
