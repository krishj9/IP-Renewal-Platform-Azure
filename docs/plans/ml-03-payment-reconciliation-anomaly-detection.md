# Vertical Slice Plan — ML Use Case 3: Payment & Reconciliation Anomaly Detection

> **Shared Foundation:** Builds on [ml-00-platform-and-m1-pro-16gb-strategy.md](ml-00-platform-and-m1-pro-16gb-strategy.md) and extends Slices 5–8 ([slice-05](slice-05-card-and-ach-api-rails.md), [slice-06](slice-06-nacha-and-virtual-card-sftp.md), [slice-07](slice-07-positive-pay-controls.md), [slice-08](slice-08-bai2-three-way-reconciliation.md)).
> **Hardware Target:** Apple M1 Pro (10-core CPU: 8P + 2E, 16-core GPU, **16GB Unified Memory**).

---

## Slice ID & BRD Mapping
- **Slice**: `ML-03: Pre-Settlement Payment, Positive Pay & BAI2 Reconciliation Anomaly Detection + AKS Packaging`
- **BRD IDs**: `BR-07` (Exception Queue), plus Slices 5–8 payment-rail & reconciliation controls (Phase 2)
- **Bounded Contexts**: `OpsAudit` (`ops` PostgreSQL schema — owns `AnomalyAssessmentRecord`, `ExceptionTicket`, and `AuditEntry`) + `Payments` pre-settlement hooks calling cross-module `IAnomalyDetectionService` (`BuildingBlocks.Application.Abstractions`) and `IExceptionTicketService` (preserving strict zero cross-module references).
- **Status**: **PLANNED** (`01-planner` ready for review).

---

## 0. ML Architecture & M1 Pro (16GB / 10-Core) Training Strategy

### Business Problem & Scope
Our deterministic payment guardrails (`FeeScheduleCalculator.FeeVarianceToleranceMinorUnits = 2_500L` / `$25.00`, `ThreeWayCashReconciliationEngine` 4-pass matcher, and `PositivePayException` 15-minute pre-cutoff auto-RETURN) enforce hard invariants, but static thresholds miss stealthy or emerging risk patterns before settlement:
1. **Sub-Tolerance Fee Creep & FX Spikes:** Foreign local agents repeatedly invoicing `+$18.00–$24.99` (staying just under the `$25.00` hard trigger) or sudden FX rate deviations `> 3σ` vs. 30-day jurisdiction norms.
2. **Positive Pay Fraud / Payee Spoofing:** Presented check/ACH debit items with homoglyph/typosquatted payee names (e.g., `"USPTO"` vs. `"USPT0-FEE-LLC"`), out-of-sequence serial numbers, unusual amount inflation, or last-minute presentments right before `BankCutoffWindow`.
3. **ACH / NACHA Batch & BAI2 Settlement Anomalies:** Sudden bursts in NACHA batch size or total dollar volume relative to tenant baseline, clustered `ACH_RETURN_R01` / `ACH_DEBIT_FILTER_R29` failures, or unexplained BAI2 Type-16 debit lines routing to `SuspenseLedgerEntry`.

### Why This Use Case Is Ideal on Your M1 Pro (16GB / 10-Core)
- **Training Footprint:** `100,000` payment/reconciliation events in `float32`/`category` dtypes consume **`< 2.5 GB` peak RAM**—trains smoothly alongside Docker Desktop, `.NET 11`, and `Angular 22`.
- **Two-Stage Hybrid Model (`n_jobs=8` on M1 Pro 8 Performance cores):**
  - **Stage A (Unsupervised Novelty Detector):** `IsolationForest` (`n_estimators=200`, `max_samples=256`, `n_jobs=8`) trained on normal transactions to surface novel, zero-day outliers (outputs normalized outlier score feature).
  - **Stage B (Supervised Risk Classifier):** `LightGBM` (`LGBMClassifier`, `n_jobs=8`, `scale_pos_weight` tuned for ~2% anomaly prevalence) + Isotonic calibration combining raw domain features + Stage A outlier score + rolling tenant/agent/jurisdiction baselines.
- **Expected Training Runtime:** ~15–60 seconds per fit; full 5-fold chronological CV + threshold calibration at `<= 2.0%` False Positive Rate in **~2–4 minutes**.
- **Inference Serving:** `< 15 ms` p95 on CPU (`< 200 MB` RAM in Docker/AKS). No GPU or external LLM API needed.

### Synthetic Dataset Strategy (`services/ml-service/src/ml_service/datasets/generate_payment_anomalies.py`)
- **Volume:** `100,000` chronologically ordered events across 18 simulated months (`seed=42`, ~`97.5%` normal / `2.5%` labeled anomalies across 5 explicit archetypes).
- **Three Event Families & Features:**
  1. *PTO / Local Agent Settlement (`PtoTransaction`):* `quoted_pto_fee_minor_units`, `actual_pto_fee_minor_units`, `quoted_agent_fee_minor_units`, `actual_agent_fee_minor_units`, `variance_minor_units`, `variance_bps_of_quote`, `rolling_30d_agent_positive_variance_rate`, `rolling_30d_jurisdiction_fx_zscore`, `pto_channel`, `jurisdiction`.
  2. *Positive Pay Presentment (`PositivePayException`):* `presented_amount_minor_units`, `issued_amount_minor_units`, `amount_delta_minor_units`, `payee_jaro_winkler_similarity_bps` (`0..10_000`), `payee_edit_distance`, `serial_sequence_gap`, `minutes_until_bank_cutoff`, `instrument_kind` (`CHECK` | `ACH_DEBIT`).
  3. *ACH Batch & BAI2 Line (`DisbursementBatch` / `Bai2TransactionLine`):* `batch_item_count`, `batch_total_minor_units`, `tenant_30d_batch_amount_zscore`, `tenant_7d_ach_return_rate_bps`, `bai2_direction` (`DEBIT` | `CREDIT`), `bai2_type_code`, `is_unmatched_reference`, `hour_of_day_utc`.
- **Injected Labeled Anomaly Archetypes (~2,500 positive rows):**
  - `SUB_TOLERANCE_FEE_CREEP`: Repeated `+$18.00–$24.99` agent overcharges across >= 3 consecutive items.
  - `FX_RATE_SPIKE`: Implied FX variance `> 3.5σ` from jurisdiction moving median.
  - `POSITIVE_PAY_PAYEE_SPOOF`: High edit-distance or homoglyph substitution (`O`/`0`, `I`/`1`) + amount bump near cutoff.
  - `NACHA_VELOCITY_BURST`: Batch dollar volume `> 4σ` above tenant 30-day rolling baseline or sudden `R29`/`R01` burst.
  - `BAI2_UNEXPLAINED_DEBIT_SPIKE`: High-value unmatched BAI2 debit with non-standard remittance text.

### Training Pipeline, Alert Budget & Release Gates (`training/train_anomaly_detector.py`)
- **Strict Chronological Split Before Preprocessing:** Months 1–12 Train → Months 13–15 Validation/Threshold Tuning → Months 16–18 Held-Out Test. All rolling tenant/agent statistics computed strictly backward-looking (zero future leakage).
- **Baseline Comparison:**
  - Baseline 0: Existing static `$25.00` variance rule (`abs(variance) > 2_500L`).
  - Baseline 1: Univariate Modified Z-Score (`|z| > 3.0`).
  - Candidate: `IsolationForest` + calibrated `LightGBM` ensemble.
- **Alert-Fatigue-Controlled Thresholds (`RiskScore` in `0..10_000` bps):**
  - Calibrated decision cutoff chosen on validation set at **`<= 2.0%` False Positive Rate** so Platform Ops is not overwhelmed by noise:
    - `0..3_999` bps → `LOW` (no ticket)
    - `4_000..6_999` bps → `MEDIUM` (logged in `ops.anomaly_assessments` for dashboard review)
    - `7_000..8_999` bps → `HIGH` (auto-opens `ExceptionTicket` in `ops.exception_tickets`)
    - `9_000..10_000` bps → `CRITICAL` (auto-opens `ExceptionTicket`, escalates urgency in Ops Queue ahead of cutoff)
- **Hard Release Gates:**
  - Beats static `$25.00` and Z-score baselines on held-out **PR-AUC** (95% CI).
  - **Recall @ `<= 2.0%` FPR:** `>= 85%` overall and `>= 80%` specifically on `SUB_TOLERANCE_FEE_CREEP` and `POSITIVE_PAY_PAYEE_SPOOF`.
  - **Latency:** `p95 < 50 ms` on single-core CPU.
  - **Artifact Integrity:** Exports `artifacts/models/payment_anomaly/v1.0.0/` with `manifest.sha256` and `eval_report.json`.

---

## 1. Domain Layer (Pure .NET 11)

**Project:** `backend/src/Modules/OpsAudit/IpPlatform.Modules.OpsAudit.Domain/` *(Zero external NuGet packages; zero `float`/`double`)*

- **Enum Extension (`Enums/OpsEnums.cs`):**
  - Add 4 explicit values to `ExceptionCategory`:
    - `ML_FEE_ANOMALY`
    - `ML_FX_SPIKE`
    - `ML_POSITIVE_PAY_RISK`
    - `ML_ACH_DEBIT_ANOMALY`
- **New Aggregate (`Aggregates/AnomalyAssessmentRecord.cs`):**
  - `TenantId`, `TargetEntityType` (`PTO_TRANSACTION` | `POSITIVE_PAY_EXCEPTION` | `DISBURSEMENT_BATCH` | `BAI2_LINE`), `TargetEntityId`, `RenewalOrderId?`.
  - `RiskScore Score` *(integer bps `0..10_000` + `RiskTier` from `BuildingBlocks.Domain`)*.
  - `string PrimaryAnomalyType`, `string ReasonCodesJson` *(top 3 human-readable SHAP/rule explanations)*.
  - `Guid? LinkedExceptionTicketId`, `string ModelName`, `string ModelVersion`, `DateTimeOffset EvaluatedAtUtc`.
- **Invariants / Rules Enforced:**
  1. **Golden Rules #1–#4 Untouched:** Anomaly scores **never** approve a `RenewalOrder`, **never** authorize a Positive Pay `PAY` override (dual-control separation of duties in `PositivePayException.DecidePay` remains strictly enforced), **never** auto-retry a PTO timeout, and **never** mark an order `CONFIRMED_PAID` or `CASH_RECONCILED`.
  2. **Deterministic Fallback Guarantee:** `ThreeWayCashReconciliationEngine` (Pass 1–4) and `PositivePayException.TryAutoReturnAtCutoff` execute deterministically regardless of ML availability or score.
  3. **Zero `float`/`double` & Strict `tenant_id` Scoping.**

---

## 2. Application Layer (Use Cases & Ports)

- **Cross-Module Port (`IpPlatform.BuildingBlocks.Application.Abstractions/IAnomalyDetectionService.cs`):**
  - Placed in `BuildingBlocks.Application.Abstractions` (exact same pattern as `IExceptionTicketService`) so `Payments.Application` can invoke pre-settlement scoring without referencing `OpsAudit`:
    ```csharp
    public interface IAnomalyDetectionService
    {
        Task<AnomalyDetectionOutcome> EvaluatePtoFeeAnomalyAsync(PtoFeeAnomalyRequest req, CancellationToken ct = default);
        Task<AnomalyDetectionOutcome> EvaluatePositivePayAnomalyAsync(PositivePayAnomalyRequest req, CancellationToken ct = default);
        Task<AnomalyDetectionOutcome> EvaluateBai2LineAnomalyAsync(Bai2LineAnomalyRequest req, CancellationToken ct = default);
    }
    ```
- **Pre-Settlement & Reconciliation Integration Hooks (`Payments.Application`):**
  - *Hook 1 (`ReconcileReceiptCommand` / PTO fee receipt check):* Evaluates `PtoFeeAnomalyRequest` even when `|actual - quoted| <= 2_500L` to catch sub-tolerance agent fee creep & FX spikes; on `HIGH`/`CRITICAL`, opens `ExceptionTicket` (`ML_FEE_ANOMALY` / `ML_FX_SPIKE`) via `IExceptionTicketService` and pauses automatic confirmation for Ops review.
  - *Hook 2 (`IngestPositivePayExceptionsCommand`):* Enriches every ingested `PositivePayException` with `EvaluatePositivePayAnomalyAsync`; on `HIGH`/`CRITICAL`, tags/escalates the linked `ExceptionTicket` (`ML_POSITIVE_PAY_RISK`) with payee-spoofing reasons so Ops/Finance prioritize `RETURN` well before `BankCutoffWindow`.
  - *Hook 3 (`IngestBai2StatementCommand`):* Evaluates unmatched/high-variance `Bai2TransactionLine` items; on `HIGH`/`CRITICAL`, opens `ExceptionTicket` (`ML_ACH_DEBIT_ANOMALY`) alongside the Pass 4 `SuspenseLedgerEntry`.
- **Queries (`OpsAudit.Application`):**
  - `ListAnomalyAssessmentsQuery` / Handler (`PLATFORM_OPS`, `FINANCE_APPROVER`; strict `tenant_id` filter).

---

## 3. Infrastructure, API & AKS Deployment Packaging

- **Python 3.14 ML Service (`services/ml-service/`):**
  - `inference/anomaly_predictor.py`: Loads `artifacts/models/payment_anomaly/v1.0.0/` (verified via `manifest.sha256`), executes Stage A `IsolationForest` + Stage B calibrated `LightGBM`, maps top SHAP features to structured reason codes.
  - `POST /v1/detect-anomaly`: Discriminated Pydantic v2 union (`pto_fee` | `positive_pay` | `bai2_line`), requires `X-Tenant-Id` and `X-Correlation-Id`.
- **`.NET 11` Infrastructure (`OpsAudit.Infrastructure`):**
  - `MlAdapters/HttpMlAnomalyDetectionAdapter.cs`: Typed `HttpClient` + `Microsoft.Extensions.Http.Resilience` (`1.5s` timeout, circuit breaker). On failure/timeout, returns `AnomalyDetectionOutcome.FallbackDeterministicOnly(...)` and logs structured telemetry—never blocks settlement ingestion or Positive Pay cutoff handling.
  - **EF Core 11 Migration (`ops` schema):**
    - Table `ops.anomaly_assessments` with fail-closed global `tenant_id` query filter and index on `(tenant_id, evaluated_at_utc DESC)`.
- **REST Endpoints (`Host.Api`):**
  - `GET /api/v1/ops/anomalies` (`PLATFORM_OPS`, `FINANCE_APPROVER`, optional `riskTier` filter).
- **Local Docker Compose, Minikube & AKS Packaging (`05-deployer`):**
  - `infra/docker-compose.yml`: `ml-service` service (`:8095`, `mem_limit: 1g`, `cpus: 2.0`).
  - `infra/k8s/local-minikube.yaml`: Add `ml-service` Deployment + ClusterIP Service.
  - `infra/helm/ip-platform/templates/ml-service-deployment.yaml` + `values.yaml` / `values-sandbox.yaml`: Non-root (`uid 1654`), `readOnlyRootFilesystem: true`, CPU-only (`250m–1000m`, `512Mi–1Gi`), HPA enabled, zero public ingress.
  - Update `README.md` and `docs/guides/00-local-setup-guide.md` with `:8095` health check and local M1 Pro training commands.

---

## 4. Angular 22 UI

- **Feature Route & Components (`frontend/src/app/features/ops/`):**
  - Enhance the Ops Exception Queue (`ExceptionTicket` table + detail drawer) with:
    - Color-coded `ML Risk` badge (`CRITICAL` red, `HIGH` orange, `MEDIUM` amber) showing calibrated risk score (`e.g., 91.4%`) and `model_version`.
    - Reason-code chips (e.g., `"Sub-tolerance local agent fee creep (4 consecutive items)"`, `"Payee typosquatting similarity 64% vs. issued payee"`).
    - Filter toggle for `ML-Flagged Exceptions` alongside existing SLA priority filters (`CRITICAL`, `HIGH`, `MEDIUM`, `LOW`).
    - Non-blocking degraded-mode banner if `ml-service` is offline (`"ML Anomaly Detection Offline — Deterministic Guardrails Active"`).
- **Role Access:** `PLATFORM_OPS` and `FINANCE_APPROVER`.

---

## 5. Verification & Exit Gate

- **Python ML & Evaluation Tests (`pytest` on M1 Pro 16GB):**
  - Deterministic dataset reproducibility (`seed=42`) & backward-only rolling feature zero-leakage test.
  - Training smoke & release-gate test: completes in `< 4 minutes` on M1 Pro using `< 2.5 GB` RAM, beats `$25` & Z-score baselines on PR-AUC, `Recall @ <= 2% FPR >= 85%`, `p95 < 50 ms`.
  - FastAPI `/v1/detect-anomaly` contract tests across all 3 event families + `400` on missing `X-Tenant-Id`.
- **`.NET 11` Unit & Architecture Tests:**
  - `Payments.UnitTests`: Existing `ThreeWayCashReconciliationEngineTests` and `PositivePayDomainTests` remain 100% green (confirming fail-closed auto-RETURN and dual-control separation of duties are untouched).
  - `IpPlatform.ArchitectureTests` (`NetArchTest`): Confirms `Payments` still has zero reference to `OpsAudit`, zero `System.Net.Http` in Application layers, and zero `float`/`double` properties.
- **Integration & Failure-Mode Tests (`Testcontainers`):**
  - Sub-tolerance fee creep (`+$22.00` repeated local agent overcharge) → `ops.anomaly_assessments` + `ops.exception_tickets` (`ML_FEE_ANOMALY`) opened atomically with immutable `ops.audit_entries`.
  - Positive Pay payee-spoofing (`"USPT0-LLC"` vs `"USPTO"`) → `ML_POSITIVE_PAY_RISK` ticket opened before cutoff; Finance/Ops `RETURN` decision works and dual-control `PAY` invariant still blocks same-actor override.
  - BAI2 unexplained debit spike → `ML_ACH_DEBIT_ANOMALY` ticket + `SuspenseLedgerEntry` created atomically.
  - Failure-mode test: `ml-service` stopped during Positive Pay & BAI2 ingestion → deterministic 4-pass reconciliation and cutoff auto-RETURN still pass `100%`.
  - Tenant isolation: Tenant B receives empty/404 results querying Tenant A's `ops.anomaly_assessments`.
- **Deployer Verification:**
  - `docker compose -f infra/docker-compose.yml config --quiet`, `helm lint infra/helm/ip-platform`, and `helm template` pass cleanly.
- **Manual Acceptance Check:**
  - Trigger simulated local-agent fee variance and Positive Pay payee mismatch in local stack; confirm `ML Risk` badge, reason codes, SLA priority, and immutable audit trail on ticket resolution in Angular 22 `/ops`.
