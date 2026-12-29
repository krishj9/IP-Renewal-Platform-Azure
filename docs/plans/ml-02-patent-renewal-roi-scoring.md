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

### Business Problem, Client Control & Value Proposition
Patent renewal fees grow sharply across a patent's 20-year term—for example, in `FeeScheduleCalculator.cs`, US maintenance fees jump from `$2,000` (Year 3.5) → `$3,760` (Year 7.5) → `$7,700` (Year 11.5), while EP and foreign patents incur compounding annual annuities plus `$150` local agent fees.

#### What This ML Use Case Actually Brings to the Table
This feature is **not** an automated dollar-valuation engine and **not** a substitute for legal/business judgment. Its real business value is **portfolio triage and disciplined renewal governance**—helping teams spend their attention and renewal budget where it matters most:

| Without ML-02 (Status Quo) | With ML-02 (Advisory ROI + Client Policy) |
|---|---|
| Every renewal gets the same manual review (or rubber-stamped `PAY`), even across hundreds of aging patents. | **Instant triage:** Automatically separates obvious *keep* candidates from high-cost, low-signal renewals that actually deserve a human conversation. |
| Rising future commitments are easy to miss when looking at one invoice at a time. | **Total-cost visibility:** Pairs this window's exact PTO/agent cost with projected cumulative remaining annuities to expiry (`MoneyPipe`, pass-through separated from service fee). |
| Risk appetite lives informally in people's heads and varies across reviewers. | **Consistent, client-owned policy:** Combines objective cost/proxy signals with each client's own strategic tags, hard "never suggest lapse" flags, and risk thresholds. |
| Decisions happen in emails/spreadsheets with no institutional memory. | **Auditable feedback loop:** Records the model score, client strategic context, and override rationale in `ops.audit_entries`, building real historical data to improve future decisions. |

> **What ML Can vs. Cannot Know (Honest Scope):**
> - **ML estimates** a calibrated likelihood of positive net ROI using *observable signals* (exact fees, remaining term, patent family breadth, forward citations, prior renewals, and any client-supplied product alignment).
> - **ML does NOT know** private business facts (product revenue protected, active licensing deals, M&A/fundraising signaling, competitor blocking leverage, active litigation, or cash constraints).
> - **Therefore, the client always decides:** Client-owned strategic profiles and hard-protection rules sit *above* the ML score in the `.NET 11` domain layer, and IP Manager instruction + Finance approval remain mandatory.

#### Illustrative Example: How Triage Works in Practice
1. **Year 3.5 US core patent** (`$2,000` fee, 16.5 yrs left, 6-country family, tagged `CORE_PRODUCT`) → **`RECOMMEND_PAY`** (`~84%`). Reviewers confirm quickly.
2. **Year 11.5 standalone patent with active license** (`$7,700` fee, small family, low citations, tagged `ACTIVE_LICENSE`) → ML score is low (`~21%`), **but client policy wins** → **`PROTECTED_BY_POLICY`** (*"Low proxy ROI suppressed by Active License flag"*).
3. **Year 11.5 standalone non-core patent** (`$7,700` fee, no product alignment, no protected tags, declining citations) → **`RECOMMEND_LAPSE`** (`~18%`). Flagged for IP Manager + Finance review to confirm whether funds are better redirected elsewhere.

#### Cold-Start vs. Real-Data Evolution
- **Phase 2 (This Slice — Synthetic Bootstrap):** Trains on `60,000` synthetic records with a simulated commercial value band to prove calibration, latency, UX, explainability, and safety gates—*not* true enterprise dollar ROI.
- **Phase 3 (Client-Grounded Feedback Loop):** Because every `PAY`/`LAPSE` decision logs the snapshot of features, model score, strategic tags, and optional override rationale, real historical client outcomes accumulate cleanly in `ops.audit_entries` for future retraining.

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
4. **Client-Owned Thresholds & Separation of Concerns (Protecting High-Value Patents):**
   - The **Python ML service** stays stateless and outputs *only* the calibrated probability (`roi_score_bps`, `0..10_000`) plus top 4 SHAP drivers—it does **not** hardcode client business policy.
   - The **`.NET 11` Domain (`RenewalRoiPolicyEvaluator`)** combines `roi_score_bps` with each tenant's own `TenantRoiPolicy` and the asset's `AssetStrategicProfile`:
     1. **Hard Client Protection Rule (Highest Priority):** If the asset carries any tenant-protected strategic flag (default: `CORE_PRODUCT`, `ACTIVE_LICENSE`, `LITIGATION_ACTIVE`, `STANDARD_ESSENTIAL`) or `ProductAlignmentScore == 3`, the final advisory status is **never** `RECOMMEND_LAPSE`—it resolves to `PROTECTED_BY_POLICY` (while still showing the raw ML score and drivers as transparent context).
     2. **Tenant-Configurable Thresholds** *(defaults shown; editable per tenant, e.g., tighter cash-conservation hurdle for startups vs. broader protection for mature enterprises)*:
        - `roi_score_bps >= PayThresholdBps` *(default `6_500` / `>= 65%`)* → `RECOMMEND_PAY`
        - `LapseThresholdBps <= roi_score_bps < PayThresholdBps` → `RECOMMEND_REVIEW`
        - `roi_score_bps < LapseThresholdBps` *(default `2_500` / `< 25%`)* → `RECOMMEND_LAPSE` *(high bar before suggesting abandonment!)*
     3. **Missing Client Context Nudge:** If `ProductAlignmentScore` is `null` and no strategic tags are set on a `RECOMMEND_LAPSE` candidate, the UI displays a prominent warning (*"Client strategic input missing — confirm alignment before lapsing"*).
   - *Model Evaluation Defaults:* Offline release gates evaluate the model at the default `6_500` / `2_500` bps thresholds.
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
    - `RoiRecommendation Recommendation` enum: `RECOMMEND_PAY = 1`, `RECOMMEND_REVIEW = 2`, `RECOMMEND_LAPSE = 3`, `UNAVAILABLE = 4`, `PROTECTED_BY_POLICY = 5`.
    - `string? PolicyReason` *(e.g., `"Suppressed by client flag: ACTIVE_LICENSE"` when `PROTECTED_BY_POLICY`)*.
    - `bool IsClientStrategicInputMissing` *(true when `ProductAlignmentScore` is null and `StrategicTags` is empty—powers the UI confirmation nudge)*.
    - `int AppliedPayThresholdBps`, `int AppliedLapseThresholdBps` *(snapshot of the tenant policy active at scoring time for audit reproducibility)*.
    - `Money CurrentWindowPassThroughCost` *(Official PTO + Agent fee — strictly separated from service fee per Golden Rule #5)*.
    - `Money CurrentWindowServiceFee`.
    - `Money ProjectedRemainingPassThroughCost` *(advisory cumulative annuity projection to expiry)*.
    - `string TopDriversJson` *(serialized top 3–5 SHAP feature attributions with direction & impact bps)*.
    - `string ModelName`, `string ModelVersion`, `DateTimeOffset ScoredAtUtc`.
  - `AssetStrategicProfile` (`AggregateRoot<Guid>` — owned in `payments` schema keyed by `(tenant_id, asset_id)` to keep `Payments` decoupled from `Docketing`):
    - `TenantId`, `AssetId`.
    - `int? ProductAlignmentScore` *(`0..3`, nullable: `0` = None/Legacy, `1` = Adjacent, `2` = Important, `3` = Core Product; validated in domain)*.
    - `StrategicTagFlags StrategicTags` *(`[Flags]` enum: `NONE`, `CORE_PRODUCT`, `DEFENSIVE`, `ACTIVE_LICENSE`, `LITIGATION_ACTIVE`, `STANDARD_ESSENTIAL`, `SUNSET_CANDIDATE`)*.
    - `string? BusinessNote` *(optional client rationale, max 500 chars)*.
    - `string UpdatedByActorId`, `DateTimeOffset UpdatedAtUtc`.
  - `TenantRoiPolicy` (`AggregateRoot<Guid>` — per-tenant configuration in `payments` schema):
    - `TenantId` (unique).
    - `int PayThresholdBps` *(default `6_500`; invariant: `0 < LapseThresholdBps < PayThresholdBps <= 10_000`)*.
    - `int LapseThresholdBps` *(default `2_500`)*.
    - `StrategicTagFlags ProtectedTags` *(default: `CORE_PRODUCT | ACTIVE_LICENSE | LITIGATION_ACTIVE | STANDARD_ESSENTIAL`)*.
    - `bool ProtectMaxProductAlignment` *(default `true`: `ProductAlignmentScore == 3` cannot resolve to `RECOMMEND_LAPSE`)*.
    - `Money? AnnualRenewalBudgetTarget` *(optional advisory benchmark for portfolio review context; never blocks `PAY`)*.
- **Domain Service:**
  - `RenewalRoiPolicyEvaluator`: Pure deterministic function mapping `(ConfidenceScore roiScore, AssetStrategicProfile? profile, TenantRoiPolicy policy)` → `(RoiRecommendation, string? policyReason, bool isClientInputMissing)`.
- **Invariants / Rules Enforced:**
  1. **Golden Rule #1 (No Silent Payments) & No Silent Abandonment:** `RenewalRoiAssessment` is 100% read-only advisory metadata. It has **zero** method or event path that calls `RenewalOrder.Instruct(...)` or `RenewalOrder.Approve(...)`.
  2. **Client Policy Always Outranks ML:** Hard-protected client flags and `ProductAlignmentScore == 3` deterministically override `RECOMMEND_LAPSE` → `PROTECTED_BY_POLICY`.
  3. **Golden Rule #5 (Honest Accounting):** Separates pass-through PTO/agent cost projections from platform service fee projections using integer minor-unit `Money` Value Objects.
  4. **Zero `float`/`double`:** All scores, thresholds, and SHAP driver weights exposed in Domain/Application use integer basis points (`int`).
  5. **Tenant Isolation:** Non-empty `TenantId` enforced on creation and every repository query (including `AssetStrategicProfile` and `TenantRoiPolicy`).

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
  - `IAssetStrategicProfileRepository : IRepository<AssetStrategicProfile, Guid>` (`GetByAssetIdAsync(Guid tenantId, Guid assetId, CancellationToken ct)`).
  - `ITenantRoiPolicyRepository : IRepository<TenantRoiPolicy, Guid>` (`GetByTenantIdAsync(Guid tenantId, CancellationToken ct)` — falls back to system defaults in memory if unconfigured).
- **Commands / Queries (MediatR):**
  - `ScoreRenewalOrderCommand` / Handler:
    - Allowed roles: `IP_MANAGER`, `FINANCE_APPROVER` (`403` otherwise); requires `X-Tenant-Id`.
    - Loads `RenewalOrder` scoped to `tenant_id` (`404` if missing/cross-tenant).
    - Loads optional `AssetStrategicProfile` (passing client `ProductAlignmentScore` into the scoring request) and `TenantRoiPolicy`.
    - Computes deterministic remaining annuity cost schedule via a pure domain helper on `FeeScheduleCalculator` (`EstimateRemainingPassThroughMinorUnits(...)`).
    - Calls `IRenewalScoringService.ScoreRenewalAsync(...)` to obtain calibrated `roi_score_bps` + top 4 SHAP drivers (never policy labels).
    - Evaluates final advisory `RoiRecommendation` via `RenewalRoiPolicyEvaluator` (enforcing client protection flags + tenant thresholds).
    - Persists `RenewalRoiAssessment` + writes immutable `ops.audit_entries` (`RENEWAL_ROI_SCORED` or `RENEWAL_ROI_UNAVAILABLE`) atomically via `IPaymentsUnitOfWork`.
  - `GetRenewalRoiAssessmentQuery` / Handler (`IP_MANAGER`, `FINANCE_APPROVER`; tenant-scoped).
  - `UpsertAssetStrategicProfileCommand` / Handler (`IP_MANAGER`; tenant-scoped):
    - Updates `ProductAlignmentScore`, `StrategicTags`, and `BusinessNote` on `payments.asset_strategic_profiles`.
    - Writes immutable `ops.audit_entries` (`ASSET_STRATEGIC_PROFILE_UPDATED`) with before/after JSON.
    - Optionally triggers re-scoring on the asset's active `ESTIMATED` `RenewalOrder` so the badge updates immediately (gracefully keeping existing quote intact if ML service is offline).
  - `UpdateTenantRoiPolicyCommand` / Handler (`COMPANY_ADMIN`, `IP_MANAGER`; tenant-scoped):
    - Validates `0 < LapseThresholdBps < PayThresholdBps <= 10_000` and persists `payments.tenant_roi_policies` + `ops.audit_entries` (`TENANT_ROI_POLICY_UPDATED`).
  - `GetTenantRoiPolicyQuery` / Handler (`COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`; tenant-scoped).
  - *Audit Enrichment & Override Feedback on `InstructRenewalCommand`:* When an IP Manager clicks `PAY` or `LAPSE`, include the latest `RenewalRoiAssessment` (`ModelVersion`, `Recommendation`, `RoiScore.BasisPoints`, `AppliedPayThresholdBps`, `AppliedLapseThresholdBps`), `AssetStrategicProfile` snapshot, and an optional `OverrideReason` (prompted in UI when overriding `RECOMMEND_PAY` → `LAPSE` or `RECOMMEND_LAPSE` → `PAY`) in the audit payload. This gives governance accurate **override-rate reporting** and creates labeled ground-truth data for future model retraining.

---

## 3. Infrastructure & API

- **Python 3.14 ML Service (`services/ml-service/`):**
  - `inference/renewal_roi_predictor.py`: Loads `artifacts/models/renewal_roi/v1.0.0/` (verified via `manifest.sha256`), validates payload via Pydantic v2, predicts calibrated probability (`roi_score_bps`), and returns top 4 SHAP explanations. *(Stateless math only — threshold mapping and protection overrides live in `.NET 11` `RenewalRoiPolicyEvaluator`.)*
  - `POST /v1/score-renewal`: Requires `X-Tenant-Id`, `X-Correlation-Id`; p95 latency `< 20 ms`.
- **`.NET 11` Infrastructure (`Payments.Infrastructure`):**
  - `MlAdapters/HttpMlRenewalScoringAdapter.cs`: Typed `HttpClient` + `Microsoft.Extensions.Http.Resilience` (`2s` timeout, circuit breaker). Returns `RenewalRoiOutcome.Unavailable(...)` on timeout/`5xx`/offline.
  - **EF Core 11 Migration (`payments` schema):**
    - Table `payments.renewal_roi_assessments` with fail-closed global `tenant_id` query filter and index on `(tenant_id, renewal_order_id, scored_at_utc DESC)`.
    - Table `payments.asset_strategic_profiles` with fail-closed global `tenant_id` query filter and unique index on `(tenant_id, asset_id)`.
    - Table `payments.tenant_roi_policies` with fail-closed global `tenant_id` query filter and unique index on `(tenant_id)`.
- **REST Endpoints (`Host.Api/Endpoints/PaymentsEndpoints.cs`):**
  - `POST /api/v1/renewals/{id}/score-roi` (`IP_MANAGER`, `FINANCE_APPROVER`) → `200 OK`.
  - `GET /api/v1/renewals/{id}/roi` (`IP_MANAGER`, `FINANCE_APPROVER`) → `200 OK` / `404`.
  - `PUT /api/v1/renewals/assets/{assetId}/strategic-profile` (`IP_MANAGER`) → `200 OK`.
  - `GET /api/v1/renewals/roi-policy` (`COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`) → `200 OK`.
  - `PUT /api/v1/renewals/roi-policy` (`COMPANY_ADMIN`, `IP_MANAGER`) → `200 OK`.

---

## 4. Angular 22 UI

- **Feature Route & Components (`frontend/src/app/features/renewals/`):**
  - Standalone `RenewalRoiBadgeComponent` embedded inside each `ESTIMATED` Renewal Order card:
    - Shows recommendation pill (`Suggest PAY` green · `Review Needed` amber · `Consider LAPSE` slate-orange · `Protected by Client Policy` indigo) + calibrated ROI score (`e.g., 84.5%`).
    - Expandable **"Why this score?"** panel listing:
      - Top 4 SHAP drivers with plain-language direction & bps impact.
      - Projected remaining pass-through annuity cost formatted with `MoneyPipe` (strictly separated from platform service fee).
      - Active policy context (applied tenant thresholds, and when suppressed, the exact client flag e.g. `"Low proxy score overridden by Active License"`).
      - Inline missing-context alert when `isClientStrategicInputMissing` is true (*"Client strategic input missing — confirm alignment before lapsing"*).
    - Prominent governance caption: *"Advisory ML Estimate (model v1.0.0) — Client policy overrides ML; IP Manager instruction and Finance approval remain mandatory."*
    - Graceful fallback pill (`"AI ROI Unavailable — Manual Review"`) when `ml-service` is offline.
  - Standalone `AssetStrategicProfileDrawerComponent` (Angular 22 **Signal Forms**, `strict: true`):
    - Lets `IP_MANAGER` set/update `Product Alignment` (`Unset` / `0–3`), toggle `Strategic Tags` (`Core Product`, `Defensive`, `Active License`, `Litigation Active`, `Standard Essential`, `Sunset Candidate`), and enter a short `Business Note`, with one-click Save & Re-score.
  - Standalone `TenantRoiPolicyPanelComponent` (Angular 22 **Signal Forms**):
    - Lets `COMPANY_ADMIN` / `IP_MANAGER` tune `Pay Threshold`, `Lapse Threshold`, protected flag rules, and optional advisory `Annual Renewal Budget Target` (formatted with `MoneyPipe`).
  - Optional `Override Reason` prompt inside the existing `Instruct` confirmation dialog whenever the IP Manager's choice diverges from the advisory recommendation (`RECOMMEND_PAY` → `LAPSE` or `RECOMMEND_LAPSE` → `PAY`).
- **Role Access:** `IP_MANAGER` can edit strategic profiles and policy; `COMPANY_ADMIN` can edit policy; `FINANCE_APPROVER` has read-only access to the ROI badge, strategic context, and policy summary (existing role guards on `Instruct` and `Approve` remain unchanged).

---

## 5. Verification & Exit Gate

- **Python ML & Evaluation Tests (`pytest` on M1 Pro 16GB):**
  - Deterministic dataset reproducibility (`seed=42`) & zero-leakage chronological split test (asserting max train decision year `<` min val year `<` min test year and scalers fit on train only).
  - Training smoke & release-gate test: completes in `< 3 minutes` on M1 Pro using `< 2 GB` RAM, beats `LogisticRegression` on PR-AUC, `ECE < 0.04`, high-value False-Lapse `< 2.0%`.
  - FastAPI `/v1/score-renewal` contract test (`0 <= roi_score_bps <= 10_000`, non-empty SHAP drivers, `p95 < 50 ms`).
- **`.NET 11` Unit & Architecture Tests:**
  - `Payments.UnitTests`:
    - Proves `ScoreRenewalOrder` never mutates `RenewalOrder.Status` (stays `ESTIMATED`), pass-through vs. service fees stay separated, and `ConfidenceScore` rejects out-of-range bps.
    - Proves `RenewalRoiPolicyEvaluator` deterministically overrides `RECOMMEND_LAPSE` → `PROTECTED_BY_POLICY` when any protected flag (`ACTIVE_LICENSE`, `LITIGATION_ACTIVE`, `CORE_PRODUCT`, `STANDARD_ESSENTIAL`) or `ProductAlignmentScore == 3` is set, respects custom tenant thresholds, flags missing client context (`isClientStrategicInputMissing`), and rejects invalid threshold ordering (`LapseThresholdBps >= PayThresholdBps`).
  - `IpPlatform.ArchitectureTests` (`NetArchTest`): All 44+ rules pass (zero `float`/`double`, zero `System.Net.Http` in `Payments.Application`, zero `Docketing` schema/infrastructure references from `Payments`).
- **Integration & Failure-Mode Tests (`Testcontainers`):**
  - Happy path: Verified docket → `ESTIMATED` order → `POST /api/v1/renewals/{id}/score-roi` persists `payments.renewal_roi_assessments` + `ops.audit_entries` → Finance still cannot approve before IP Manager clicks `Instruct(PAY)`.
  - Client policy override path: Low-scoring order (`roi_score_bps < 2_500`) tagged `ACTIVE_LICENSE` via `PUT /strategic-profile` re-scores as `PROTECTED_BY_POLICY` (not `RECOMMEND_LAPSE`) and commits `ASSET_STRATEGIC_PROFILE_UPDATED` + `RENEWAL_ROI_SCORED` audit entries.
  - Tenant policy isolation & customization: Updating Tenant A's thresholds (`7_500` / `1_500`) changes Tenant A's recommendation without affecting Tenant B; Tenant B receives `404` requesting `/score-roi`, `/roi`, or `/strategic-profile` on Tenant A's asset/order.
  - Failure-mode test: `ml-service` stopped/timeout → `/score-roi` returns graceful `UNAVAILABLE`, existing `/api/v1/renewals` quotes, strategic profile edits, and `Instruct`/`Approve` workflows succeed `100%`.
- **Manual Acceptance Check:**
  - Compare three cases in the Angular 22 Renewals view: (1) Year 3.5 US core patent (`RECOMMEND_PAY`), (2) Year 11.5 standalone patent tagged `ACTIVE_LICENSE` (`PROTECTED_BY_POLICY`, raw low score visible), and (3) Year 11.5 standalone non-core patent with no alignment input (`RECOMMEND_LAPSE` + missing-context warning). Verify SHAP explanations, `MoneyPipe` formatting, Signal Form strategic profile edits, and override rationale capture in `ops.audit_entries`.
