# ML Platform Foundation & M1 Pro (16GB / 10-Core) Training Strategy

> **Planning Gate (`01-planner`):** This document is the shared architecture, hardware-sizing, and MLOps foundation for all Phase 2 ML use cases in `docs/plans/`. It breaks down the overarching plan into three independent, vertical-slice use-case plans explicitly tuned for **Apple M1 Pro (10-core CPU: 8P + 2E, 16-core GPU, 16GB Unified Memory)**.

## Index of Phase 2 ML Plans (`docs/plans/`)

| Plan File | Scope & Bounded Context | BRD Mapping | M1 Pro 16GB Training Profile | Status |
|---|---|---|---|---|
| **[ml-00-platform-and-m1-pro-16gb-strategy.md](ml-00-platform-and-m1-pro-16gb-strategy.md)** *(this file)* | Shared `services/ml-service/` (Python 3.14 FastAPI), `.NET 11` Ports & `ConfidenceScore`/`RiskScore` VOs, `NetArchTest` rules, Model Registry, Fallback & AKS Parity | Shared Foundation (`ML Slice 1–2`) | `< 1 GB` serving · `n_jobs=8` local training defaults | **PLANNED** |
| **[ml-01-ai-docketing-pdf-extraction.md](ml-01-ai-docketing-pdf-extraction.md)** | **Use Case 1:** AI Docketing & PDF Field Extraction (`Docketing` BC) | `BR-02`, `BR-09` (Phase 2) | Tier 1 local `PyMuPDF + Tesseract + LightGBM calibrator` (`< 2 GB` RAM); optional `LayoutLMv3-base` MPS (`~5 GB`, Docker off); optional Tier 2 Gemini API fallback | **PLANNED** |
| **[ml-02-patent-renewal-roi-scoring.md](ml-02-patent-renewal-roi-scoring.md)** | **Use Case 2:** Patent Renewal ROI & Abandonment Scoring (`Payments` BC) | `BR-03`, `BR-12` (Phase 2) | **Ideal on M1 Pro 16GB:** LightGBM / XGBoost / LogReg + Isotonic + SHAP (`50K–100K` rows, `< 1.8 GB` RAM, ~10–30s/fold) | **PLANNED** |
| **[ml-03-payment-reconciliation-anomaly-detection.md](ml-03-payment-reconciliation-anomaly-detection.md)** | **Use Case 3:** Payment, Positive Pay & BAI2 Anomaly Detection (`OpsAudit` + `Payments` BCs) | `BR-07`, Slices 5–8 (Phase 2) | **Ideal on M1 Pro 16GB:** IsolationForest + LightGBM ensemble (`100K` rows, `< 2.5 GB` RAM, ~15–60s fit) | **PLANNED** |

---

## 1. Target Developer Hardware Budget: Apple M1 Pro (10-Core CPU, 16GB Unified Memory)

All training scripts, thread defaults, batch sizes, and Docker memory limits across `ml-01` through `ml-03` are engineered specifically for this machine:

### Memory & CPU Budget

| Execution Mode | OS + IDE Overhead | Existing Local Stack (Docker + .NET + Angular) | Available Headroom for ML | Recommended ML Workloads |
|---|---|---|---|---|
| **Mode A: Full Local Stack Running** *(Postgres, RabbitMQ, Azurite, SFTP, Mock Bank, `.NET 11`, `Angular 22`)* | `~5.0–6.0 GB` | `~4.0–5.0 GB` *(cap Docker Desktop at `4–5 GB`)* | **`~5.0–6.5 GB`** | Running `ml-service` inference (`< 512 MB`), synthetic data generation, training Use Case 2 (Renewal ROI) & Use Case 3 (Anomaly Detection), running `pytest` & `.NET` integration tests |
| **Mode B: Dedicated Local Training** *(Docker Desktop stopped during training)* | `~4.5–5.5 GB` | `0 GB` | **`~10.5–11.5 GB`** | Larger hyperparameter sweeps (`Optuna`), full 2,000-PDF synthetic generation + OCR evaluation, optional `LayoutLMv3-base` (`~125M` params) PyTorch MPS fine-tuning, or inference-only 3B 4-bit MLX experiments |

### Hard M1 Pro 16GB Engineering Guardrails
1. **CPU Threading (`n_jobs=8`):** The M1 Pro 10-core CPU has **8 Performance cores + 2 Efficiency cores**. All `LightGBM`, `XGBoost`, `scikit-learn`, and `multiprocessing` pools default to `n_jobs=8` (`OMP_NUM_THREADS=8`), saturating performance cores while reserving the 2 efficiency cores so macOS, IDE, and terminal stay responsive.
2. **Memory-Efficient Tabular Dtypes:** Synthetic datasets and feature matrices use `float32`, `int32`/`int64`, and `category` dtypes (cutting RAM usage by ~50% vs. default `float64`/`object`).
3. **No 7B+ VLM/LLM Fine-Tuning on 16GB RAM:** Fine-tuning 7B–11B Vision-Language Models via MLX QLoRA requires ~12–18 GB active unified memory with PDF image/context tokens and will cause severe macOS swap thrashing on a 16GB M1 Pro. Use Case 1 therefore uses a **Tier 1 deterministic/classical local stack** (`PyMuPDF` + `Tesseract` + calibrated layout/LightGBM scorer, `< 2 GB` RAM) with an **optional Tier 2 Gemini API fallback** for complex scanned/foreign PDFs.
4. **Native macOS Host for Training vs. CPU Container for Serving:** Docker Desktop on macOS runs a Linux VM and cannot pass Apple Silicon Metal/MPS GPUs into containers.
   - **Training & evaluation** run natively on macOS in `services/ml-service/.venv` (managed by `uv`).
   - **Serving (`docker-compose.yml` and AKS)** runs lightweight **CPU-only inference** (`LightGBM`, `XGBoost`, `scikit-learn`, `PyMuPDF`, `Tesseract`) in a non-root container capped at `1 GB` RAM—requiring **zero GPU node pools in AKS**.

---

## 2. Local Mac vs. Gemini Enterprise / Cloud ML Evaluation

| Platform | Actual Role | Fit for Custom Tabular Training (`ml-02`, `ml-03`) | Fit for PDF Extraction (`ml-01`) | Decision |
|---|---|---|---|---|
| **Local M1 Pro (16GB, 10-core)** | Local Python 3.14 (`uv`), `scikit-learn`, `LightGBM`, `XGBoost`, `SHAP`, `PyMuPDF`, `Tesseract`, optional PyTorch MPS (`LayoutLMv3-base`) | **Best Choice.** Zero cost, `< 2.5 GB` RAM, 10–60s fits, 100% private & deterministic. | **Best Default (Tier 1).** Offline digital + OCR extraction with calibrated confidence routing. | **Primary Training & Default Inference Environment** |
| **Gemini Enterprise** *(Enterprise AI Assistant / RAG & Grounding)* | Corporate AI assistant, Workspace/SharePoint connectors, RAG search, governed employee agents. | **Not Viable.** Cannot train custom LightGBM/XGBoost/IsolationForest models, run CV pipelines, or export versioned model artifacts for microservices. | **Not Viable for programmatic API.** Designed for interactive employee chat/search rather than deterministic low-latency microservice extraction. | **Do Not Use for ML Training or Backend Inference** |
| **Gemini API** *(e.g., `gemini-2.5-flash` structured JSON)* | Programmatic multimodal LLM API with native PDF vision input & strict JSON schema outputs. | **Wrong Tool.** Non-deterministic, costly per row, inferior calibration on structured numeric/tabular data. | **Strong Optional Tier-2 Escalation.** Excels on skewed scans, hand-stamped foreign Office Actions, and non-English grants with zero fine-tuning. | **Optional Feature-Flagged Provider Behind `IDocumentExtractionService`** |
| **Azure Machine Learning (Azure ML)** | Managed cloud ML training, GPU compute, MLflow registry, Private Link + Entra Workload Identity. | **Phase 3 Cloud Path** (aligned natively with `infra/terraform/main.tf` Azure VNet, ACR, Blob, Key Vault). | **Phase 3 Cloud Path** (GPU fine-tuning or Azure AI Document Intelligence if needed at enterprise scale). | **Defer Until Production Scale (>5M rows or CI/CD cloud retraining required)** |
| **Google Cloud Vertex AI** | Managed GCP ML platform (Custom GPUs, Gemini SFT, BigQuery ML). | Viable only if standardizing analytics/ML on GCP (adds cross-cloud IAM/egress vs. Azure AKS). | Native Gemini SFT / Document AI if GCP-first. | **Alternative Cloud Path Only if Adopting GCP** |

---

## 3. Shared Clean Architecture & `NetArchTest` Contracts (`ML Slice 2`)

Every use-case plan (`ml-01`, `ml-02`, `ml-03`) plugs into the `.NET 11` Modular Monolith via this shared contract foundation so all **44+ existing `NetArchTest` rules** in `backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs` remain strictly green:

### Slice ID & BRD Mapping
- **Slice**: `ML-00 (Shared Serving & Port Contracts): Python 3.14 FastAPI Shell + .NET Resilient ML Ports`
- **BRD IDs**: Shared enabler for `BR-02`, `BR-03`, `BR-07`, `BR-09`, `BR-12` (Phase 2)

### 1. Domain Layer (Pure .NET 11 — Zero `float`/`double`)
- **Why:** `DependencyRuleTests.DomainAndApplication_DoNotExposeFloatOrDoubleProperties` fails CI if *any* public property in any Domain or Application assembly uses `float` or `double`.
- **New Value Objects (`IpPlatform.BuildingBlocks.Domain`):**
  - `ConfidenceScore`: Immutable Value Object backed by `int BasisPoints` (`0..10_000`, where `9_500` = `95.00%`), `decimal Percentage => BasisPoints / 100m`, `bool IsBelow(ConfidenceScore threshold)`.
  - `RiskScore`: Immutable Value Object backed by `int BasisPoints` (`0..10_000`) + `RiskTier` enum (`LOW`, `MEDIUM`, `HIGH`, `CRITICAL`).
- **Golden Rules Invariants:** Neither Value Object grants authority to verify dockets, instruct/approve renewals, retry timeouts, or mark orders `CONFIRMED_PAID` / `CASH_RECONCILED`.

### 2. Application Layer (Port Placements Respecting Module Isolation)
- `IDocumentExtractionService` → `IpPlatform.Modules.Docketing.Application.Ports`
- `IRenewalScoringService` → `IpPlatform.Modules.Payments.Application.Ports`
- `IAnomalyDetectionService` → `IpPlatform.BuildingBlocks.Application.Abstractions` *(same cross-module pattern as `IExceptionTicketService`, keeping `Payments` and `OpsAudit` completely decoupled per `DependencyRuleTests`)*
- Every outcome DTO includes `bool IsAvailable` and `string? FallbackReason` so callers degrade gracefully without exceptions.

### 3. Infrastructure & API (`services/ml-service/` + `.NET` Adapters)
- **Standalone Python 3.14 (`FastAPI`) Service (`services/ml-service/`, port `:8095`):**
  - Mirrors `services/mock-bank-gateway/` repo convention.
  - Endpoints: `GET /health/live`, `GET /health/ready`, `POST /v1/extract`, `POST /v1/score-renewal`, `POST /v1/detect-anomaly`.
  - Middleware enforces `X-Tenant-Id` and `X-Correlation-Id` headers on `/v1/*`; stateless in-memory processing (zero cross-tenant caching or PDF persistence).
  - **Versioned Model Registry (`artifacts/models/<model_name>/v<major>.<minor>.<patch>/`):** Every bundle contains serialized model + calibrator, `feature_schema.json`, `training_metadata.json`, `eval_report.json`, and `manifest.sha256`. Startup verifies SHA-256 checksums and fails closed on tampering.
- **`.NET 11` Infrastructure Adapters (`*.Infrastructure` only — never `Application`):**
  - `HttpMlDocumentExtractionAdapter`, `HttpMlRenewalScoringAdapter`, `HttpMlAnomalyDetectionAdapter` using `IHttpClientFactory` + `Microsoft.Extensions.Http.Resilience` (bounded timeout + circuit breaker opening for `30s` after 5 consecutive failures).
- **Local Docker Compose & AKS Parity:**
  - `infra/docker-compose.yml`: `ml-service` container on `:8095` (`mem_limit: 1g`, `cpus: 2.0`), wired via `MlService__BaseUrl`. Developers can point `MlService__BaseUrl=http://localhost:8095` at a native macOS `uvicorn` server during local experiments.
  - `infra/helm/ip-platform/templates/ml-service-deployment.yaml`: ClusterIP-only Deployment (`runAsNonRoot: true`, `runAsUser: 1654`, `readOnlyRootFilesystem: true`, `250m–1000m` CPU, `512Mi–1Gi` RAM, optional Azure Key Vault CSI mount if Gemini API fallback is enabled).

### 4. Graceful Fallback Matrix (Zero MVP Regression)
| Port | Timeout | Behavior When `ml-service` Is Down/Slow |
|---|---|---|
| `IDocumentExtractionService` | `15s` | PDF upload (`BR-09`) succeeds; returns `Unavailable`; IP Manager enters fields manually; `DeterministicDeadlineCalculator` still runs. |
| `IRenewalScoringService` | `2s` | `RenewalOrder` quote (`BR-03`) displays full `FeeScheduleCalculator` breakdown with `"AI ROI Score Unavailable"` badge. |
| `IAnomalyDetectionService` | `1.5s` | Deterministic guardrails (`FeeScheduleCalculator.ExceedsTolerance > $25`, 4-pass `ThreeWayCashReconciliationEngine`, fail-closed `PositivePayException` cutoff watchdog) remain 100% active + warning metric emitted. |

### 5. Verification & Exit Gate (Shared Foundation)
- **Unit Tests:** `.NET` tests for `ConfidenceScore` / `RiskScore` bounds (`0..10_000`); `pytest` FastAPI `TestClient` contract tests (missing `X-Tenant-Id` → `400`, tampered `manifest.sha256` → fail-closed).
- **Architecture Fitness Tests:** Extend `DependencyRuleTests.cs` to assert `Docketing.Application` and `OpsAudit.Application` never reference `System.Net.Http`, and all ML DTOs/VOs have zero `float`/`double` properties.
- **Resilience Integration Tests:** WireMock / stopped-container tests proving timeout, `503`, and connection refused return clean `Unavailable` outcomes without throwing unhandled errors or blocking MVP flows.
- **Deployer Check:** `docker compose -f infra/docker-compose.yml config --quiet` and `helm lint infra/helm/ip-platform` pass cleanly.

---

## 4. Recommended Execution Order on Your M1 Pro (16GB / 10-Core)

Execute each use case as an independent vertical stream after standing up the minimal Python `uv` workspace:

1. **Start with `ml-02` (Renewal ROI) or `ml-03` (Anomaly Detection) Slice 1** — Fastest local Mac wins (`< 2 GB` RAM, trains in `< 60 seconds`, zero OCR/system-binary dependencies, proves the full `uv` + synthetic generator + baseline comparison + SHAP + `manifest.sha256` + FastAPI + `.NET` port pattern end-to-end).
2. **Next: Shared `ml-00` FastAPI Shell & `.NET` Resilient Ports** — Wires `:8095` into Docker Compose and `.NET 11` with `NetArchTest` and circuit-breaker fallback verification.
3. **Complete `ml-02` & `ml-03` Full Vertical Slices** — Add EF Core migrations, endpoints, Angular 22 UI views, and Testcontainers integration tests.
4. **Finish with `ml-01` (AI Docketing & PDF Extraction)** — Adds `PyMuPDF` + `Tesseract` + synthetic Grant/OA PDF generator, `Docketing` extraction draft workflow, Angular 22 confidence review drawer, and optional feature-flagged Gemini API Tier-2 fallback.
