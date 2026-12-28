# Vertical Slice Plan — ML Use Case 2: Patent Renewal ROI & Abandonment Scoring

> **Shared Foundation:** Builds on [ml-00-platform-and-m1-pro-16gb-strategy.md](ml-00-platform-and-m1-pro-16gb-strategy.md) and extends [slice-03-renewals-payments-and-ops.md](slice-03-renewals-payments-and-ops.md).
> **Hardware Target:** Apple M1 Pro (10-core CPU: 8P + 2E, 16-core GPU, **16GB Unified Memory**).

---

## Slice ID & BRD Mapping
- **Slice**: `ML-02: Advisory Patent Renewal ROI & Abandonment Scoring`
- **BRD IDs**: `BR-03` (Itemized Quotes & Decisions), `BR-12` (Analytics & Valuation — Phase 2)
- **Bounded Context**: `Payments` (`payments` PostgreSQL schema), writing immutable audit records into `ops.audit_entries` via `IAuditEntryWriter` + `AuditSaveChangesInterceptor`.
- **Status**: **PLANNED** (`01-planner` ready for review).

---

## 0. ML Architecture & M1 Pro (16GB / 10-Core) Training Strategy

### Business Problem & Scope
Patent renewal fees grow sharply across a patent's 20-year term—for example, in `FeeScheduleCalculator.cs`, US maintenance fees jump from `$2,000` (Year 3.5) → `$3,760` (Year 7.5) → `$7,700` (Year 11.5), while EP and foreign patents incur compounding annual annuities plus `$150` local agent fees. IP Managers and Finance Approvers need a transparent, calibrated, **advisory** ROI score at quote review time (`ESTIMATED` state) to spot low-value patents worth considering for `LAPSE` without risking accidental abandonment of high-value core patents.

### Why This Use Case Is Ideal on Your M1 Pro (16GB / 10-Core)
- **Training Footprint:** `50,000–100,000` tabular rows in `float32`/`category` dtypes consume **`< 1.8 GB` peak RAM**—runs comfortably *even with Docker Desktop, `.NET 11`, and `Angular 22` running simultaneously*.
- **CPU Utilization:** `LightGBM` (`n_jobs=8`, `force_col_wise=True`) and `XGBoost` (`tree_method="hist"`, `nthread=8`) saturate all 8 M1 Pro Performance cores while leaving the 2 Efficiency cores free for macOS.
- **Expected Training Runtime:**
  - Single model fit: **3–12 seconds**.
  - Full benchmark (Naive + Logistic Regression baseline vs. LightGBM vs. XGBoost, 5-fold chronological CV, Isotonic calibration, SHAP TreeExplainer + bootstrapped 95% CIs): **~90–180 seconds**.
- **Inference Serving:** Single-row LightGBM + SHAP TreeExplainer runs in **`< 10 ms` p95** on CPU (`< 150 MB` RAM in Docker/AKS). No GPU or external LLM API needed.

### Synthetic Dataset Strategy (`services/ml-service/src/ml_service/datasets/generate_renewal_roi.py`)
- **Volume:** `60,000` historical patent/trademark renewal decision records (`seed=42`, grant years `2008–2025`, decision years `2012–2026`).
- **Domain-Aligned Features:**
  - *Exact `FeeScheduleCalculator` Cost Features (integer minor units in source, scaled inside pipeline):* `current_pto_fee_minor_units`, `current_agent_fee_minor_units`, `current_service_fee_minor_units`, `cumulative_remaining_cost_minor_units`, `cost_per_remaining_year_minor_units`, `pto_channel` (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`).
  - *Lifecycle & Jurisdiction Features:* `asset_type` (`PATENT`, `TRADEMARK`), `jurisdiction` (`US`, `EP`, `GB`, `DE`, `JP`, `CN`, `OTHER`), `window_ordinal` (`1..20`), `patent_age_years`, `remaining_term_years`.
  - *Portfolio Value Proxies (with realistic ~8–15% missingness + explicit missingness indicator columns):* `family_size` (jurisdictions in same family), `forward_citation_count`, `technology_domain` (`ROBOTICS`, `SEMICONDUCTOR`, `SOFTWARE`, `BIOTECH`, `MECHANICAL`), `product_alignment_score` (`0..3`, nullable), `prior_renewals_paid_count`, `jurisdiction_historical_lapse_rate` *(computed strictly inside training folds prior to decision timestamp)*.
- **Target & Ground Truth:** Binary economic payoff outcome (`positive_net_roi`: `1` = `PAY` justified, `0` = `LAPSE` justified) + latent simulated commercial value band (allowing asymmetric regret evaluation where falsely recommending `LAPSE` on a core patent costs `10x` paying one unnecessary annuity).

### Training Pipeline & ML Best Practices (`training/train_renewal_roi.py`)
1. **Strict Chronological Split Before Preprocessing (Zero Leakage):**
   - Train: Decision years `2012–2022` (~70%)
   - Validation / Calibration: Decision years `2023–2024` (~15%)
   - Held-Out Test: Decision years `2025–2026` (~15%)
2. **Preprocessing Fit Strictly on Train Fold:** Missingness indicators (`*_is_missing`), median imputation for numeric, `OrdinalEncoder`/`OneHotEncoder` (or native LightGBM categoricals), `StandardScaler` for Logistic Regression baseline.
3. **Model Comparison:**
   - Baseline 0: Naive Majority Class (`PAY` always).
   - Baseline 1: Regularized `LogisticRegression` (L2).
   - Candidate A: `LightGBM` (`LGBMClassifier`, `n_jobs=8`) + `CalibratedClassifierCV(method="isotonic")`.
   - Candidate B: `XGBoost` (`XGBClassifier`, `tree_method="hist"`, `nthread=8`) + Isotonic calibration.
4. **Asymmetric Decision Thresholds (Protecting High-Value Patents):**
   - `roi_score_bps >= 6_500` (`>= 65%` calibrated positive-ROI probability) → `RECOMMEND_PAY`
   - `2_500 <= roi_score_bps < 6_500` → `RECOMMEND_REVIEW`
   - `roi_score_bps < 2_500` (`< 25%` probability) → `RECOMMEND_LAPSE` *(high bar before suggesting abandonment!)*
5. **Explainability & Slice Analysis:** `SHAP TreeExplainer` extracts top 4 human-readable positive/negative feature drivers per renewal; slice evaluation reports PR-AUC, Brier Score, ECE, and False-Lapse Regret broken down by `jurisdiction`, `window_ordinal`, and `asset_type`, with bootstrapped 95% confidence intervals.

### Hard Release Gates
- Selected GBDT beats `LogisticRegression` on held-out test **PR-AUC** (non-overlapping 95% CI).
- **Calibration:** `ECE < 0.04` and Brier Score improves over uncalibrated model.
- **Safety:** False-Lapse rate on top-quartile high-value patents **`< 2.0%`**.
- **Artifact Integrity:** Exports `artifacts/models/renewal_roi/v1.0.0/` with `manifest.sha256` and `eval_report.json`.

---

## 1. Domain Layer (Pure .NET 11)

**Project:** `backend/src/Modules/Payments/IpPlatform.Modules.Payments.Domain/` *(Zero external NuGet packages; zero `float`/`double`)*

- **Aggregates / Entities:**
  - `RenewalRoiAssessment` (`AggregateRoot<Guid>`):
    - `TenantId`, `RenewalOrderId`, `AssetId`, `JurisdictionCode`, `WindowLabel`.
    - `ConfidenceScore RoiScore` *(integer bps `0..10_000`, from `BuildingBlocks.Domain`)*.
    - `RoiRecommendation Recommendation` enum: `RECOMMEND_PAY = 1`, `RECOMMEND_REVIEW = 2`, `RECOMMEND_LAPSE = 3`, `UNAVAILABLE = 4`.
    - `Money CurrentWindowPassThroughCost` *(Official PTO + Agent fee — strictly separated from service fee per Golden Rule #5)*.
    - `Money CurrentWindowServiceFee`.
    - `Money ProjectedRemainingPassThroughCost` *(advisory cumulative annuity projection to expiry)*.
    - `string TopDriversJson` *(serialized top 3–5 SHAP feature attributions with direction & impact bps)*.
    - `string ModelName`, `string ModelVersion`, `DateTimeOffset ScoredAtUtc`.
- **Invariants / Rules Enforced:**
  1. **Golden Rule #1 (No Silent Payments) & No Silent Abandonment:** `RenewalRoiAssessment` is 100% read-only advisory metadata. It has **zero** method or event path that calls `RenewalOrder.Instruct(...)` or `RenewalOrder.Approve(...)`.
  2. **Golden Rule #5 (Honest Accounting):** Separates pass-through PTO/agent cost projections from platform service fee projections using integer minor-unit `Money` Value Objects.
  3. **Zero `float`/`double`:** All scores and SHAP driver weights exposed in Domain/Application use integer basis points (`int`).
  4. **Tenant Isolation:** Non-empty `TenantId` enforced on creation and every repository query.

---

## 2. Application Layer (Use Cases & Ports)

**Project:** `backend/src/Modules/Payments/IpPlatform.Modules.Payments.Application/` *(Zero `System.Net.Http` per `DependencyRuleTests.PaymentsApplication_DoesNotDependOnHttpClientOrCryptoXml`)*

- **Port Interfaces (`Ports/`):**
  - `IRenewalScoringService`:
    ```csharp
    public interface IRenewalScoringService
    {
        Task<RenewalRoiOutcome> ScoreRenewalAsync(
            RenewalScoringRequest request,
            CancellationToken ct = default);
    }
    ```
  - `IRenewalRoiAssessmentRepository : IRepository<RenewalRoiAssessment, Guid>` (`GetLatestByOrderIdAsync(Guid tenantId, Guid renewalOrderId, CancellationToken ct)`).
- **Commands / Queries (MediatR):**
  - `ScoreRenewalOrderCommand` / Handler:
    - Allowed roles: `IP_MANAGER`, `FINANCE_APPROVER` (`403` otherwise); requires `X-Tenant-Id`.
    - Loads `RenewalOrder` scoped to `tenant_id` (`404` if missing/cross-tenant).
    - Computes deterministic remaining annuity cost schedule via a pure domain helper on `FeeScheduleCalculator` (`EstimateRemainingPassThroughMinorUnits(...)`).
    - Calls `IRenewalScoringService.ScoreRenewalAsync(...)`.
    - Persists `RenewalRoiAssessment` + writes immutable `ops.audit_entries` (`RENEWAL_ROI_SCORED` or `RENEWAL_ROI_UNAVAILABLE`) atomically via `IPaymentsUnitOfWork`.
  - `GetRenewalRoiAssessmentQuery` / Handler (`IP_MANAGER`, `FINANCE_APPROVER`; tenant-scoped).
  - *Audit Enrichment on `InstructRenewalCommand`:* When an IP Manager clicks `PAY` or `LAPSE`, include the latest `RenewalRoiAssessment` (`ModelVersion`, `Recommendation`, `RoiScore.BasisPoints`) in the audit payload so governance can measure human override rates.

---

## 3. Infrastructure & API

- **Python 3.14 ML Service (`services/ml-service/`):**
  - `inference/renewal_roi_predictor.py`: Loads `artifacts/models/renewal_roi/v1.0.0/` (verified via `manifest.sha256`), validates payload via Pydantic v2, predicts calibrated probability (`roi_score_bps`), maps to `RECOMMEND_PAY | RECOMMEND_REVIEW | RECOMMEND_LAPSE`, and returns top 4 SHAP explanations.
  - `POST /v1/score-renewal`: Requires `X-Tenant-Id`, `X-Correlation-Id`; p95 latency `< 20 ms`.
- **`.NET 11` Infrastructure (`Payments.Infrastructure`):**
  - `MlAdapters/HttpMlRenewalScoringAdapter.cs`: Typed `HttpClient` + `Microsoft.Extensions.Http.Resilience` (`2s` timeout, circuit breaker). Returns `RenewalRoiOutcome.Unavailable(...)` on timeout/`5xx`/offline.
  - **EF Core 11 Migration (`payments` schema):**
    - Table `payments.renewal_roi_assessments` with fail-closed global `tenant_id` query filter and index on `(tenant_id, renewal_order_id, scored_at_utc DESC)`.
- **REST Endpoints (`Host.Api/Endpoints/PaymentsEndpoints.cs`):**
  - `POST /api/v1/renewals/{id}/score-roi` (`IP_MANAGER`, `FINANCE_APPROVER`) → `200 OK`.
  - `GET /api/v1/renewals/{id}/roi` (`IP_MANAGER`, `FINANCE_APPROVER`) → `200 OK` / `404`.

---

## 4. Angular 22 UI

- **Feature Route & Components (`frontend/src/app/features/renewals/`):**
  - Standalone `RenewalRoiBadgeComponent` embedded inside each `ESTIMATED` Renewal Order card:
    - Shows recommendation pill (`Suggest PAY` green · `Review Needed` amber · `Consider LAPSE` slate-orange) + calibrated ROI score (`e.g., 84.5%`).
    - Expandable **"Why this score?"** panel listing the top 4 SHAP drivers + projected remaining pass-through annuity cost formatted with `MoneyPipe` (strictly separated from platform service fee).
    - Prominent governance caption: *"Advisory ML Estimate (model v1.0.0) — IP Manager instruction and Finance approval remain mandatory."*
    - Graceful fallback pill (`"AI ROI Unavailable — Manual Review"`) when `ml-service` is offline.
- **Role Access:** `IP_MANAGER` and `FINANCE_APPROVER` (read-only advisory widget; does not alter existing role guards on `Instruct` and `Approve`).

---

## 5. Verification & Exit Gate

- **Python ML & Evaluation Tests (`pytest` on M1 Pro 16GB):**
  - Deterministic dataset reproducibility (`seed=42`) & zero-leakage chronological split test (asserting max train decision year `<` min val year `<` min test year and scalers fit on train only).
  - Training smoke & release-gate test: completes in `< 3 minutes` on M1 Pro using `< 2 GB` RAM, beats `LogisticRegression` on PR-AUC, `ECE < 0.04`, high-value False-Lapse `< 2.0%`.
  - FastAPI `/v1/score-renewal` contract test (`0 <= roi_score_bps <= 10_000`, non-empty SHAP drivers, `p95 < 50 ms`).
- **`.NET 11` Unit & Architecture Tests:**
  - `Payments.UnitTests`: Proves `ScoreRenewalOrder` never mutates `RenewalOrder.Status` (stays `ESTIMATED`), pass-through vs. service fees stay separated, and `ConfidenceScore` rejects out-of-range bps.
  - `IpPlatform.ArchitectureTests` (`NetArchTest`): All 44+ rules pass (zero `float`/`double`, zero `System.Net.Http` in `Payments.Application`).
- **Integration & Failure-Mode Tests (`Testcontainers`):**
  - Happy path: Verified docket → `ESTIMATED` order → `POST /api/v1/renewals/{id}/score-roi` persists `payments.renewal_roi_assessments` + `ops.audit_entries` → Finance still cannot approve before IP Manager clicks `Instruct(PAY)`.
  - Failure-mode test: `ml-service` stopped/timeout → `/score-roi` returns graceful `UNAVAILABLE`, existing `/api/v1/renewals` quotes and `Instruct`/`Approve` workflows succeed `100%`.
  - Tenant isolation: Tenant B receives `404` requesting `/score-roi` or `/roi` on Tenant A's `RenewalOrder`.
- **Manual Acceptance Check:**
  - Compare a Year 3.5 US core patent (`RECOMMEND_PAY`) vs. a Year 11.5 standalone non-core patent (`RECOMMEND_REVIEW` / `RECOMMEND_LAPSE`) in the Angular 22 Renewals view and verify SHAP explanations + `MoneyPipe` formatting.
