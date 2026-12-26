# End-to-End Test Sample Files (`docs/samples/`)

Ready-to-use, format-valid **mock** fixtures for exercising every workflow of the IP & Trademark Renewal Platform locally (via UI, Scalar `/scalar/v1`, or `curl`). None of these files contain real customer data, real bank numbers, or real government records.

| File | Format / Spec | Used In (UI / Endpoint) | Notes |
| :--- | :--- | :--- | :--- |
| **`sample-grant-certificate.pdf`** | PDF 1.4 (`%PDF-1.4`, 1 page) | `/portfolio` upload · `POST /api/v1/documents` | Mock EP Patent Grant Certificate (`EP-9876543-B1`). |
| **`sample-manual-receipt.pdf`** | PDF 1.4 (`%PDF-1.4`, 1 page) | `/ops` (`MANUAL_RECEIPT`) · `POST /api/v1/documents` | Mock PTO payment receipt PDF for manual exception resolution. |
| **`sample-pto-bulk-batch.csv`** | CSV (9 columns) | `MockBulkPtoAdapter` · `POST /api/v1/renewals/bulk/dispatch` | Matches the exact USPTO Bulk CSV format uploaded to SFTP `/upload/*.csv`. |
| **`sample-bai2-statement.bai2`** | ANSI X9.43 BAI2 (`01`/`02`/`03`/`88`/`16`/`49`/`98`/`99`) | `/ops` (BAI2 ingest) · `POST /api/v1/ops/reconciliation/bai2/ingest` | Valid control totals (`101027500`, 14 physical lines). Contains 1 funding credit, 1 exact PTO debit, 1 wire debit (`+$10.00` bank fee within `$25.00` tolerance), and 1 unmatched `699` analysis charge (`$15.00` suspense). |
| **`sample-bai2-tampered.bai2`** | ANSI X9.43 BAI2 (tampered `99` trailer) | `POST /api/v1/ops/reconciliation/bai2/ingest` | Intentionally altered `99` trailer (`101027599`) to verify fail-closed `422 BAI2_CONTROL_TOTAL_MISMATCH`. |
| **`sample-positive-pay-issues.ppay`** | Pipe-delimited (`H\|` / `I\|` / `T\|` + SHA-256) | `PositivePayIssueFileGenerator` · `POST /api/v1/payments/positive-pay/issues/transmit` | Matches outbound Check (`CHECK`) and ACH Debit Rule (`ACH_DEBIT_RULE`) issue files with verified SHA-256 detail checksum. |
| **`sample-positive-pay-exceptions.txt`** | Pipe-delimited (`E\|...`) | `IngestPositivePayExceptionsCommand` | Two suspect bank items (`PAYEE_AND_AMOUNT_MISMATCH` and `UNLISTED_ACH_ORIGINATOR`) with `T-15m` auto-`RETURN` cutoff timestamps. |
| **`sample-nacha-return-r02.ach`** | Strict 94-byte NACHA Return Addenda (`799R02...`) | `IngestNachaReturnFileCommand` | Isolated `R02` (Account Closed) return record for trace `021000020000001`. |
| **`sample-bank-ack.txt`** | Pipe-delimited (`ACK\|...`) | `IngestBankFunctionalAckCommand` | Bank ODFI functional `ACCEPTED` acknowledgment for batch `NACHA-20261226-001`. |
| **`sample-vcard-settlement.psv`** | Pipe-delimited (`S\|...`) | `IngestVirtualCardSettlementFileCommand` | Virtual card clearing settlement line (`CLEARED`, `120000` minor units = `$1,200.00`). |

## Quick Test Commands

Replace `<TENANT_ID>` with a tenant UUID from `POST /api/v1/tenants` (or `/onboarding`):

```bash
# 1. Test valid BAI2 ingestion (200 OK)
jq -Rs '{rawBai2Content: ., pollSftp: false}' docs/samples/sample-bai2-statement.bai2 | \
  curl -s -X POST http://localhost:5080/api/v1/ops/reconciliation/bai2/ingest \
    -H "Content-Type: application/json" \
    -H "X-Tenant-Id: <TENANT_ID>" \
    -H "X-Actor-Id: ops-1" \
    -H "X-Role: PLATFORM_OPS" \
    -d @-

# 2. Test fail-closed tampered BAI2 rejection (422 BAI2_CONTROL_TOTAL_MISMATCH)
jq -Rs '{rawBai2Content: ., pollSftp: false}' docs/samples/sample-bai2-tampered.bai2 | \
  curl -i -s -X POST http://localhost:5080/api/v1/ops/reconciliation/bai2/ingest \
    -H "Content-Type: application/json" \
    -H "X-Tenant-Id: <TENANT_ID>" \
    -H "X-Actor-Id: ops-1" \
    -H "X-Role: PLATFORM_OPS" \
    -d @-
```

> **Note:** For real-time matching against your own live `RenewalOrder` records, swap the `key-out:1` / `100045` / `021000020000001` references in these templates with your actual order's `idempotencyKey`, Positive Pay serial, or NACHA trace number. For `sample-bai2-statement.bai2`, also update the `03`/`49`/`98`/`99` control totals whenever amounts change.
