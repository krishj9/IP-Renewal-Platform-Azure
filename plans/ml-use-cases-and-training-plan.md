# ML Use Cases & Training Architecture Plan — IP & Trademark Management Platform (Phase 2)

> **Split into Per-Use-Case Plans (`docs/plans/`):** This overview has been broken down into four standalone, execution-ready plans tuned specifically for **Apple M1 Pro (10-core CPU, 16GB Unified Memory)** in `docs/plans/`:
> - [ml-00-platform-and-m1-pro-16gb-strategy.md](../docs/plans/ml-00-platform-and-m1-pro-16gb-strategy.md) — Shared ML platform, M1 Pro 16GB hardware budget, `.NET 11` ports & `NetArchTest` rules
> - [ml-01-ai-docketing-pdf-extraction.md](../docs/plans/ml-01-ai-docketing-pdf-extraction.md) — Use Case 1: AI Docketing & PDF Field Extraction (`Docketing` BC)
> - [ml-02-patent-renewal-roi-scoring.md](../docs/plans/ml-02-patent-renewal-roi-scoring.md) — Use Case 2: Patent Renewal ROI & Abandonment Scoring (`Payments` BC)
> - [ml-03-payment-reconciliation-anomaly-detection.md](../docs/plans/ml-03-payment-reconciliation-anomaly-detection.md) — Use Case 3: Payment & Reconciliation Anomaly Detection (`OpsAudit` + `Payments` BCs)

> **Planning Gate (`01-planner`):** This document defines the Phase 2 Machine Learning architecture, local-first training strategy, Clean Architecture integration contracts, and vertical-slice roadmap for the IP & Trademark Management Platform. It builds strictly on the implemented MVP (`BR-01` through `BR-09`, Slices 1–8) without compromising any of the **5 Golden Business Rules**, **multi-tenant isolation**, or **`NetArchTest` architectural invariants**.

---

## Executive Summary & Architectural Alignment

Our existing MVP consists of a `.NET 11` Modular Monolith (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) backed by 4 isolated PostgreSQL 16 schemas, MassTransit (`RabbitMQ` ↔ `Azure Service Bus`), Blob Storage (`Azurite` ↔ `Azure Blob Storage`), an Angular 22 Signal Forms SPA, and a standalone companion service pattern established by `services/mock-bank-gateway/`.

Adding Phase 2 ML capabilities introduces three engineering constraints verified directly against the repository:

1. **Human-in-the-Loop & Golden Rules Are Non-Negotiable:** ML models produce **advisory signals, draft extractions, and pre-settlement risk flags only**. No model may auto-verify a `DocketEvent`, invoke `RenewalOrder.Instruct(...)` or `RenewalOrder.Approve(...)`, auto-retry a PTO timeout, or mark a `RenewalOrder` `CONFIRMED_PAID` / `CASH_RECONCILED`.
2. **Existing `NetArchTest` Fitness Constraints (`DependencyRuleTests.cs`):**
   - `DomainAndApplication_DoNotExposeFloatOrDoubleProperties` forbids `float` and `double` on *all* public properties across every `Domain` and `Application` assembly. All ML confidence scores, ROI probabilities, and anomaly scores in `.NET` Domain/Application types **must** use integer basis points (`int BasisPoints`, `0..10_000` representing `0.00%..100.00%`) or `decimal` wrapped in dedicated Value Objects (`ConfidenceScore`, `AnomalyScore`, `RoiScore`).
   - `PaymentsApplication_DoesNotDependOnHttpClientOrCryptoXml` and `ApplicationLayers_HaveNoInfrastructureOrHostDependencies` forbid `System.Net.Http` in Application layers. All HTTP clients calling the Python ML service **must** live strictly in `*.Infrastructure` behind Clean Architecture Port Interfaces.
   - Cross-module dependency tests (`DocketingModule_DoesNotDependOnOtherModules`, `PaymentsModule_DoesNotDependOnOtherModules`, `OpsAuditModule_DoesNotDependOnOtherModules`) forbid direct module-to-module references. Any ML port consumed across contexts (such as pre-settlement anomaly checks in `Payments` that create `ops.exception_tickets`) must use `IpPlatform.BuildingBlocks.Application.Abstractions` (mirroring `IExceptionTicketService`).
3. **Local-First Training, Lightweight CPU Serving:** Tabular ML models and baseline PDF OCR/extraction train locally on Apple Silicon Macs at zero cloud cost and run on standard CPU containers in Docker Compose and AKS—avoiding expensive cloud GPU node pools while preserving a clean pluggable boundary for optional Gemini API multimodal extraction on complex scanned PDFs.

---

## 1. Prioritized IP Domain ML Use Cases (Phase 2)

```mermaid
flowchart LR
    subgraph UC1["Use Case 1: AI Docketing (Docketing BC)"]
        PDF["Uploaded Grant / OA PDF\n(DocumentAttachment)"] --> EXT["IDocumentExtractionService"]
        EXT --> DRAFT["Extraction Draft +\nPer-Field Confidence (bps)"]
        DRAFT --> DET["DeterministicDeadlineCalculator"]
        DET --> UNV["DocketEvent (UNVERIFIED)\nMandatory IP Manager Verify"]
    end

    subgraph UC2["Use Case 2: Renewal ROI (Payments BC)"]
        ORD["RenewalOrder (ESTIMATED)\n+ FeeScheduleCalculator"] --> ROI["IRenewalScoringService"]
        ROI --> ADV["Advisory PAY / LAPSE / REVIEW\n+ SHAP Drivers"]
        ADV --> HUM["IP Manager Instruct\n+ Finance Approve Gate"]
    end

    subgraph UC3["Use Case 3: Anomaly Detection (OpsAudit + Payments)"]
        TX["PtoTransaction / PositivePay /\nBAI2 Statement Line"] --> ANOM["IAnomalyDetectionService"]
        ANOM --> TKT["ExceptionTicket (ops.exception_tickets)\nSLA Priority + Risk Reasons"]
        TKT --> OPS["Platform Ops / Finance\nHuman Disposition"]
    end
```

### Use Case 1: AI Docketing & PDF Field Extraction (`Docketing` BC)

- **BRD Mapping:** Extends `BR-02` (Asset & Deadline Tracking) and `BR-09` (Document Attachments) into Phase 2 AI-assisted docketing.
- **Business Problem:** IP Managers currently manually transcribe `official_number`, `jurisdiction`, `grant_date`, `filing_date`, `asset_type`, and `title` from uploaded Patent Grant or Office Action PDFs (`DocumentAttachment`). Transcription errors (e.g., mistaking publication date for grant date or swapping US/EP date formats `MM/DD/YYYY` vs. `DD.MM.YYYY`) directly risk missed statutory deadlines.
- **Inputs:**
  - Uploaded PDF bytes / tenant-scoped stream from `IFileStorageService` (`DocumentAttachment`, max `20 MB`, validated SHA-256).
  - Optional metadata hint (`document_kind`: `PATENT_GRANT`, `TRADEMARK_CERTIFICATE`, `OFFICE_ACTION`).
- **Outputs (Per-Field Extraction Contract):**
  - Extracted candidate fields: `official_number`, `jurisdiction` (`US`, `EP`, `GB`, `DE`, `JP`, etc.), `asset_type` (`PATENT` / `TRADEMARK`), `title`, `filing_date`, `grant_date`, plus any ML-detected `proposed_deadlines[]` (e.g., Office Action response due date or maintenance reminder printed on notice).
  - Per-field calibrated confidence score in basis points (`0..10_000`), page index, bounding box coordinates, and raw snippet provenance for side-by-side PDF verification in Angular 22.
  - Per-field triage status: `HIGH_CONFIDENCE` vs. `LOW_CONFIDENCE_REVIEW_REQUIRED` (calibrated threshold, e.g., `< 9_500` bps for critical statutory fields `grant_date`, `jurisdiction`, `official_number`; `< 8_500` bps for `title`).
- **Golden Business Rule & Domain Integration Guardrails:**
  - **Deterministic Deadlines Remain Source of Truth:** Once an IP Manager accepts/corrects extracted fields to create an `IpAsset`, `DeterministicDeadlineCalculator.CalculateInitialEvents(...)` calculates the statutory renewal windows (`US-3.5YR/7.5YR/11.5YR`, `EP-YR-XX`, `TM-10YR`). If the PDF also contains an ML-proposed deadline that disagrees with `DeterministicDeadlineCalculator`, the discrepancy is explicitly flagged as `DEADLINE_CONFLICT` in the UI.
  - **Mandatory `UNVERIFIED` Gate:** Every `DocketEvent` created from an AI-extracted draft enters `VerificationStatus.UNVERIFIED`—never `VERIFIED`. Only an authenticated `IP_MANAGER` calling `VerifyDocketEventCommand` can verify it.
  - **Immutable Audit Trail (Golden Rule #4):** Both the raw ML extraction payload (with `model_name`, `model_version`, per-field confidence bps) and any human overrides before submission are recorded in `ops.audit_entries`.
  - **Tenant Isolation:** PDFs are streamed per `tenant_id`; `ml-service` processes documents statelessly in memory and never persists customer PDFs or cross-tenant caches.

---

### Use Case 2: Patent Renewal ROI & Abandonment Scoring (`Payments` BC / Analytics)

- **BRD Mapping:** Extends `BR-03` (Itemized Quotes & Decisions) and `BR-12` (Analytics & Valuation — Phase 2).
- **Business Problem:** Patent maintenance fees escalate sharply over a 20-year lifecycle (e.g., in `FeeScheduleCalculator`, US maintenance rises from `$2,000` at 3.5yr → `$3,760` at 7.5yr → `$7,700` at 11.5yr; EP and foreign renewals compound annually through Year 20 plus local agent fees). IP teams routinely over-pay on low-value legacy patents because they lack quantitative ROI guidance at decision time.
- **Model Family:** Tabular gradient-boosted decision trees (**LightGBM** primary, benchmarked against **XGBoost** and a regularized **Logistic Regression** baseline) with post-hoc probability calibration (Isotonic / Platt scaling) and **SHAP TreeExplainer** per-prediction feature attributions.
- **Feature Set (Strictly Tabular, Zero Leakage):**
  - *Cost features (from `FeeScheduleCalculator` & `RenewalOrder`):* Current window pass-through fee + agent fee + service fee (minor units), cumulative remaining annuity cost to expiration, cost-to-remaining-term ratio, `PtoChannel` (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`).
  - *Asset lifecycle features (from `IpAsset` / `DocketEvent` snapshot):* `asset_type`, `jurisdiction`, patent age (years since filing/grant), remaining statutory life, current window ordinal (`3.5YR`, `7.5YR`, `11.5YR`, `EP-YR-03..20`).
  - *Portfolio & business value proxies (Phase 2 optional metadata / synthetic in Slice 1):* Patent family size (number of jurisdictions sharing priority), forward citation proxy / technology class, product-line alignment flag, prior-window renewal streak, tenant historical lapse rate in same jurisdiction/class (computed strictly from historical training folds before decision timestamp).
- **Outputs:**
  - Calibrated retention/positive-ROI probability (`roi_score_bps`: `0..10_000`), estimated net expected value band (minor units, advisory), and discrete advisory recommendation: `RECOMMEND_PAY`, `RECOMMEND_REVIEW`, or `RECOMMEND_LAPSE` (using asymmetric decision thresholds—high bar to recommend `LAPSE` because abandoning a core patent is irreversible).
  - Top 3–5 human-readable SHAP factor explanations (e.g., `"+18% remaining 12.5yr term + 4-country family"`, `"-24% Year 11.5 fee jump ($7,700) with zero product alignment"`).
- **Golden Business Rule & Domain Integration Guardrails:**
  - **Golden Rule #1 (No Silent Payments) & No Silent Abandonment:** The recommendation is strictly **read-only advisory metadata** attached to an `ESTIMATED` `RenewalOrder`. The ML service has zero authority to call `RenewalOrder.Instruct(PAY | LAPSE)` or `RenewalOrder.Approve(...)`.
  - **Golden Rule #5 (Honest Accounting):** All cost projections preserve the separation between `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE` in integer minor units (`long`), never mixing service revenue with pass-through government costs.
  - **Golden Rule #4 (Unchangeable History):** When an IP Manager records `InstructRenewalCommand`, the active `model_version` and advisory recommendation are captured in the audit context so downstream governance can track human-vs-model agreement rates.

---

### Use Case 3: Payment & Reconciliation Anomaly Detection (`OpsAudit` BC + `Payments` Pre-Settlement Hooks)

- **BRD Mapping:** Extends `BR-07` (Exception Queue) and Slices 5–8 (Card/ACH Rails, NACHA/Virtual Card Batches, Positive Pay Controls, BAI2 3-Way Cash Reconciliation).
- **Business Problem:** Deterministic rules in `FeeScheduleCalculator` (`$25.00` hard tolerance) and `ThreeWayCashReconciliationEngine` catch explicit threshold breaches *after* they cross static limits, but miss subtler or systemic financial risks:
  1. **Gradual / Sub-Tolerance Fee Creep & FX Spikes:** Local agents repeatedly billing `+$24.00` (just under the `2_500L` tolerance) or sudden FX rate deviations inconsistent with jurisdiction norms.
  2. **Positive Pay Fraud / Check & ACH Debit Spoofing:** Subtle payee-name alteration (e.g., `"USPTO"` vs. `"USPT0-LLC"`), unusual presented check serial gaps, duplicate-like amounts just before `BankCutoffWindow`, or unauthorized ACH debits bypassing company-ID filters.
  3. **Batch & Settlement Anomalies:** Sudden spike in NACHA batch volume/amount vs. tenant historical baseline, clustered `ACH_RETURN_R01` / `ACH_DEBIT_FILTER_R29` failures, or unexplained BAI2 Type-16 debits landing in `SuspenseLedgerEntry`.
- **Model Family (Two-Stage Ensemble):**
  - **Stage A (Unsupervised Outlier Detector):** `IsolationForest` (and/or robust per-jurisdiction/tenant Modified Z-Score features) to detect novel, previously unseen anomalies across continuous monetary and velocity distributions.
  - **Stage B (Supervised Risk Classifier):** `LightGBM` binary classifier trained on labeled historical + synthetic anomalies (fee creep, FX spikes, Positive Pay payee-distance spoofing, ACH return bursts, BAI2 unexplained debits) producing a calibrated `anomaly_score_bps` (`0..10_000`), risk tier (`LOW`, `MEDIUM`, `HIGH`, `CRITICAL`), and top reason codes.
- **Integration Points (Pre-Settlement & Reconciliation Hooks):**
  - *Hook 1 (Pre-Settlement PTO / Agent Fee Check):* Scores `PtoTransaction` actual vs. quoted fees & FX implied rate before confirming or auto-accepting within-tolerance variances.
  - *Hook 2 (Positive Pay Exception Ingestion):* Enriches `IngestPositivePayExceptionsCommand` with payee Levenshtein/Jaro-Winkler similarity, serial-sequence delta, amount ratio, and time-to-cutoff risk score—prioritizing high-risk items for `DECIDED_RETURN` well before the 15-minute fail-closed cutoff watchdog (`TryAutoReturnAtCutoff`).
  - *Hook 3 (BAI2 / ACH Batch Monitoring):* Scores outbound `DisbursementBatch` prior to SFTP upload and inbound `Bai2TransactionLine` items during `IngestBai2StatementCommand` to flag suspicious debits or recurring variance patterns.
- **Golden Business Rule & Domain Integration Guardrails:**
  - **Golden Rule #1 & #3 (No Silent Payments / Never Auto-Retry Timeouts):** Anomaly detection **never** approves a payment, **never** overrides a Positive Pay `PAY` dual-control check, and **never** triggers an automatic retry.
  - **Golden Rule #2 ("Sent" Is Not "Paid"):** Low anomaly score never bypasses Leg 3 receipt verification or Leg 2 BAI2 settlement matching.
  - **Exception Queue Routing (`OpsAudit` BC):** High/Critical anomalies open an `ExceptionTicket` in `ops.exception_tickets` via `IExceptionTicketService` using new explicit `ExceptionCategory` enum values (`ML_FEE_ANOMALY`, `ML_FX_SPIKE`, `ML_POSITIVE_PAY_RISK`, `ML_ACH_DEBIT_ANOMALY`), inheriting `SlaPriorityCalculator` urgency based on statutory `DueDate`.

---

## 2. Training Feasibility Evaluation: Local Mac vs. Gemini Enterprise

### 2.1 Local Mac (Apple Silicon — Unified Memory / PyTorch MPS / Apple MLX / scikit-learn)

Apple Silicon Macs share a high-bandwidth Unified Memory pool across CPU and GPU, making them unusually capable for both classical ML and quantized local LLM/VLM experimentation at **$0 marginal compute cost**.

| Workload | Library / Stack on macOS | 16 GB Unified Memory | 24 GB Unified Memory | 32 GB–64 GB+ Unified Memory | Expected Local Training Time | Verdict |
|---|---|---|---|---|---|---|
| **Synthetic Data Generation** (Tabular + 2K–5K Patent PDFs) | Python 3.14, `numpy`, `pandas`, `Faker`, `ReportLab`, `Pillow` | Easily feasible (`< 2 GB` RAM) | Easily feasible | Easily feasible | 10–90 sec (tabular) · 1–3 min (2K PDFs) | **Train Locally** |
| **Use Case 2: Renewal ROI** (`50K–500K` rows) | `scikit-learn`, `LightGBM`, `XGBoost`, `SHAP`, `optuna` | Easily feasible (`< 2–3 GB` RAM) | Easily feasible | Easily feasible | 5–45 sec per fit · 2–5 min for 5-fold CV + tuning | **Train Locally** |
| **Use Case 3: Anomaly Detection** (`100K–500K` rows) | `scikit-learn` (`IsolationForest`), `LightGBM`, `SHAP` | Easily feasible (`< 2–3 GB` RAM) | Easily feasible | Easily feasible | 5–60 sec per fit · 2–6 min full benchmark | **Train Locally** |
| **Use Case 1 — Tier A: Digital PDF + Local OCR + Token/Layout Classifier** | `PyMuPDF`, `PaddleOCR`/`Tesseract`, `LayoutLMv3-base` (~125M params, PyTorch MPS) | Feasible (`~4–6 GB` peak VRAM; close heavy browser tabs during training) | Comfortable | Comfortable alongside full Docker stack | 10–25 min for 2K synthetic docs on MPS | **Train Locally** |
| **Use Case 1 — Tier B: Local VLM/LLM Fine-Tuning (LoRA/QLoRA)** | **Apple MLX** (`mlx-lm` / `mlx-vlm`), 4-bit quantized Qwen2.5-VL / Llama-3.2-Vision | **Tight:** 3B–4B 4-bit fine-tuning OK; 7B+ risks swap thrashing (~10–11 GB available after macOS) | **Feasible:** 7B 4-bit QLoRA (short–medium context) | **Sweet Spot:** 7B–14B 4-bit QLoRA + full local dev stack (`Docker`, `.NET`, `Angular`) | 20–60 min for 2K–5K examples on M2/M3/M4 Pro/Max | **Optional Local (24GB+)** |

**Key Local Mac Benefits & One Crucial Caveat:**
- **Zero Cost & Instant Iteration:** Zero cloud GPU spin-up latency, no idle VM billing, deterministic random seeds, and complete privacy (sensitive patent grants and bank statements never leave the developer machine).
- **macOS Docker Caveat (Important!):** Docker Desktop on macOS runs inside a Linux VM and **cannot expose Apple Silicon Metal (MPS/MLX) GPUs** to containers. Therefore:
  - **Model training & MPS/MLX experiments** run natively on the macOS host inside `services/ml-service/.venv` (managed via `uv`).
  - **Containerized inference (`docker-compose.yml` & AKS)** runs fast **CPU-optimized inference** (`LightGBM`, `XGBoost`, `scikit-learn`, `ONNX Runtime`, `PyMuPDF` + `Tesseract`), keeping AKS pod memory requests modest (`512Mi–1Gi`) with zero GPU node pool costs.

---

### 2.2 Gemini Enterprise Viability (Honest Engineering Assessment)

It is important to distinguish **Gemini Enterprise** from **Google Cloud Vertex AI**, **Gemini Developer/Vertex API**, and **Azure Machine Learning**:

| Platform / Offering | What It Actually Is | Viable for Custom ML Training (Use Cases 2 & 3)? | Viable for Document Extraction Inference (Use Case 1)? | Fit for This Repository |
|---|---|---|---|---|
| **Gemini Enterprise** *(enterprise AI assistant / workspace / agentic search & grounding)* | Enterprise productivity assistant, corporate data connectors, RAG/grounding over Docs/Drive/SharePoint, governed no-code/low-code agents. | **No.** Does not provide custom tabular ML training (LightGBM/XGBoost/IsolationForest), custom cross-validation pipelines, SHAP artifact export, or custom microservice model hosting. | **Indirect only** (human-in-chat summarization/Q&A, not a deterministic low-latency programmatic microservice API embedded in `.NET` docketing). | **Not recommended** for training or programmatic inference. Suitable only as an optional knowledge-worker assistant *outside* the core transactional platform. |
| **Gemini API** *(e.g., Gemini 2.5 Flash / Pro via Google AI Studio or Vertex AI API)* | Programmatic multimodal LLM API supporting native PDF vision input and strict JSON Schema structured outputs. | **No** for tabular ROI or anomaly detection (wrong tool: higher latency, non-deterministic, costly per row, poor tabular calibration). | **Yes — Strongest option for complex scanned/foreign PDFs** where local OCR + layout rules fail to reach confidence threshold. Zero training required for V1; supports prompt/schema versioning. | **Recommended as optional Tier-2 fallback provider** behind `IDocumentExtractionService` (feature-flagged, tenant opt-in). |
| **Azure Machine Learning (Azure ML)** | Managed cloud ML training, GPU compute clusters, MLflow model registry, pipelines, Private Link + Entra Workload Identity. | **Yes — Best cloud match if cloud training is ever needed.** Native to our existing Azure VNet, Private Link, ACR, Blob Storage, Key Vault (`infra/terraform/main.tf`). | **Yes** (can host fine-tuned LayoutLMv3/VLM endpoints on Azure GPU or Azure AI Document Intelligence). | **Phase 3 Cloud Scale Path** (only when real production data exceeds single-Mac scale or requires automated cloud retraining pipelines). |
| **Google Cloud Vertex AI** | Managed GCP ML platform (Custom Training GPUs, AutoML Tabular, Gemini Supervised Fine-Tuning `SFT`, BigQuery ML). | **Yes** (if migrating analytics/ML to GCP). Adds cross-cloud networking/IAM/billing overhead against our Azure AKS production stack. | **Yes** (native Gemini API + SFT + Document AI). | **Alternative Cloud Path** only if the organization standardizes its data/ML estate on GCP rather than Azure. |

---

### 2.3 Clear Hybrid Recommendation

Adopt a **Local-First Hybrid Architecture** with clean provider boundaries:

1. **Default to Local Mac (`services/ml-service/` native `.venv`) for ALL training, synthetic data generation, and evaluation:**
   - **Use Case 2 (Renewal ROI)** and **Use Case 3 (Anomaly Detection):** 100% trained, calibrated, and evaluated locally on Mac (`LightGBM` / `XGBoost` / `IsolationForest` / `scikit-learn` / `SHAP`). Model artifacts are small (`< 20 MB`), deterministic, and serve on CPU in `< 20 ms` in both Docker Compose and AKS.
   - **Use Case 1 (PDF Extraction — Tier 1 Default):** Local deterministic PDF text extraction (`PyMuPDF`) + local OCR fallback (`Tesseract`/`PaddleOCR`) + calibrated regex/layout field extractor (with optional local MLX LoRA experiments on 24GB+ Macs). Runs 100% offline with zero API cost and zero external data egress.
2. **Optional Pluggable LLM API Boundary (`DocumentExtractorBackend` Strategy) for Tier 2 Complex PDFs:**
   - Inside `services/ml-service/`, abstract PDF extraction behind a provider interface supporting:
     - `local_ocr_layout` *(default — zero cost, fully offline, works in CI and local Docker)*
     - `local_mlx_vlm` *(optional local Apple Silicon host mode for 24GB+ Macs)*
     - `gemini_api` *(optional managed multimodal Gemini API structured JSON extraction — invoked only when enabled via config AND either selected explicitly or triggered as an escalation when `local_ocr_layout` returns low confidence on scanned/multi-language PDFs)*.
   - Because this boundary sits cleanly behind `.NET`'s `IDocumentExtractionService` port and `services/ml-service/`'s versioned HTTP contract, swapping or disabling external LLM calls requires **zero changes** to `.NET` Domain, Application, or Angular 22 code.
3. **Defer Cloud GPU Training (Azure ML / Vertex AI) Until Triggered by Concrete Scale Thresholds:**
   - Only introduce **Azure ML** (preferred for Azure VNet/Private Link parity) when: (a) real multi-tenant training datasets exceed ~5M rows or require automated nightly retraining in CI/CD, (b) compliance prohibits developer-workstation access to production training data, or (c) custom VLM fine-tuning requires multi-GPU H100/A100 throughput.

---

## 3. Clean Architecture Integration & MLOps Plan

### 3.1 System Topology & Clean Architecture Boundaries

`services/ml-service/` mirrors the existing standalone service convention established by `services/mock-bank-gateway/`:

```mermaid
flowchart TB
    subgraph Mono[".NET 11 Modular Monolith (backend/)"]
        subgraph Dock["Docketing BC"]
            D_APP["Application\nIDocumentExtractionService"]
            D_INF["Infrastructure\nHttpMlDocumentExtractionAdapter\n(Polly Timeout + Circuit Breaker)"]
        end
        subgraph Pay["Payments BC"]
            P_APP["Application\nIRenewalScoringService"]
            P_INF["Infrastructure\nHttpMlRenewalScoringAdapter"]
        end
        subgraph BB["BuildingBlocks.Application"]
            BB_PORT["IAnomalyDetectionService\nConfidenceScore (int bps)\nAnomalyScore (int bps)"]
        end
        subgraph Ops["OpsAudit BC"]
            O_INF["Infrastructure\nHttpMlAnomalyDetectionAdapter\n+ IExceptionTicketService"]
        end
    end

    subgraph ML["services/ml-service/ (Python 3.14 + FastAPI :8095)"]
        API["FastAPI App\n/v1/extract\n/v1/score-renewal\n/v1/detect-anomaly\n/health/live | /health/ready"]
        REG["Versioned Model Registry\n(artifacts/models/<name>/<semver>/)"]
        PROV["Extractor Providers\nlocal_ocr_layout | local_mlx_vlm | gemini_api"]
        TRAIN["Offline Training & Eval Harness\n(Local Mac .venv / uv)"]
    end

    D_APP -.implemented by.-> D_INF
    P_APP -.implemented by.-> P_INF
    BB_PORT -.implemented by.-> O_INF

    D_INF -->|"HTTP + X-Tenant-Id + X-Correlation-Id"| API
    P_INF -->|"HTTP + X-Tenant-Id + X-Correlation-Id"| API
    O_INF -->|"HTTP + X-Tenant-Id + X-Correlation-Id"| API

    API --> REG
    API --> PROV
    TRAIN -->|"Publishes versioned model +\nSHA-256 + eval_report.json"| REG
```

### 3.2 Standalone Python 3.14 (`FastAPI`) Service Layout

```text
services/ml-service/
├── pyproject.toml                        # Python 3.14, uv lockfile, strict typing (mypy/ruff)
├── uv.lock
├── Dockerfile                            # Multi-stage CPU-only non-root container (uid 1654, AKS-ready)
├── .env.example                          # ML_EXTRACTOR_BACKEND=local_ocr_layout, GEMINI_API_KEY (optional)
├── src/ml_service/
│   ├── main.py                           # FastAPI app, structured logging, X-Tenant-Id/X-Correlation-Id middleware
│   ├── config.py                         # Pydantic Settings (thresholds, model versions, backend flags)
│   ├── schemas/                          # Pydantic v2 strict contracts (integer bps + minor units)
│   │   ├── extraction.py                 # DocumentExtractionRequest/Response (per-field bps + bbox)
│   │   ├── renewal_roi.py                # RenewalScoreRequest/Response (roi_score_bps + SHAP factors)
│   │   └── anomaly.py                    # AnomalyScoreRequest/Response (anomaly_score_bps + reason codes)
│   ├── providers/
│   │   ├── base.py                       # DocumentExtractorBackend Protocol
│   │   ├── local_ocr_layout.py           # PyMuPDF + Tesseract + calibrated layout/regex extractor
│   │   ├── local_mlx_vlm.py              # Optional Apple Silicon MLX VLM provider (macOS host only)
│   │   └── gemini_api.py                 # Optional Gemini API structured JSON fallback provider
│   ├── inference/
│   │   ├── registry.py                   # Semantic model loader + SHA-256 integrity verification
│   │   ├── renewal_roi_predictor.py      # LightGBM + calibrator + SHAP TreeExplainer
│   │   └── anomaly_predictor.py          # IsolationForest + LightGBM ensemble + reason mapper
│   ├── datasets/                         # Deterministic seeded synthetic data generators
│   │   ├── generate_pdf_grants.py        # Clean + noisy/scanned US/EP/GB/JP Patent Grant & OA PDFs
│   │   ├── generate_renewal_roi.py       # 50K+ patent renewal lifecycle & payoff rows (chronological)
│   │   └── generate_payment_anomalies.py # 100K+ PTO/PositivePay/ACH/BAI2 rows + injected anomalies
│   └── training/                         # Local Mac training & evaluation scripts
│       ├── train_renewal_roi.py          # Split -> preprocess -> Baseline vs LightGBM vs XGBoost -> calibrate -> export
│       ├── train_anomaly_detector.py     # Split -> IsolationForest + LightGBM -> threshold tuning -> export
│       └── evaluate_extraction.py        # Evaluates local extractor (and optional providers) on synthetic PDFs
├── artifacts/                            # Git-ignored binaries; tiny test fixtures or manifest tracked
│   └── models/
│       ├── renewal_roi/v1.0.0/           # model.joblib, calibrator.joblib, feature_schema.json, eval_report.json, manifest.sha256
│       └── payment_anomaly/v1.0.0/
└── tests/
    ├── test_schemas_and_contracts.py
    ├── test_synthetic_generators.py
    ├── test_training_pipeline_smoke.py
    └── test_fastapi_endpoints.py
```

### 3.3 `.NET 11` Clean Architecture Port Interfaces & `NetArchTest` Compliance

To guarantee all 44+ existing `NetArchTest` rules in `backend/tests/IpPlatform.ArchitectureTests/DependencyRuleTests.cs` remain green:

1. **Zero `float`/`double` in Domain & Application:**
   - Introduce immutable Value Objects in `IpPlatform.BuildingBlocks.Domain`:
     - `ConfidenceScore` (`int BasisPoints`, validated `0..10_000`, helper `decimal Percentage => BasisPoints / 100m`, `bool IsBelow(ConfidenceScore threshold)`).
     - `RiskScore` (`int BasisPoints`, validated `0..10_000`, `RiskTier`: `LOW`, `MEDIUM`, `HIGH`, `CRITICAL`).
   - All monetary inputs/outputs continue using `Money` (`long AmountMinorUnits`, `string Currency`).
2. **Exact Port Placements (Respecting Module Isolation):**
   - `IDocumentExtractionService` → `IpPlatform.Modules.Docketing.Application.Ports`
     - `Task<DocumentExtractionOutcome> ExtractFieldsAsync(DocumentExtractionRequest request, CancellationToken ct = default);`
   - `IRenewalScoringService` → `IpPlatform.Modules.Payments.Application.Ports`
     - `Task<RenewalRoiOutcome> ScoreRenewalAsync(RenewalScoringRequest request, CancellationToken ct = default);`
   - `IAnomalyDetectionService` → `IpPlatform.BuildingBlocks.Application.Abstractions` *(cross-module contract, identical pattern to `IExceptionTicketService`, allowing `Payments` pre-settlement hooks and `OpsAudit` queue triage to share one contract without cross-referencing modules)*.
     - `Task<AnomalyDetectionOutcome> EvaluatePaymentAnomalyAsync(PaymentAnomalyRequest request, CancellationToken ct = default);`
     - `Task<AnomalyDetectionOutcome> EvaluatePositivePayAnomalyAsync(PositivePayAnomalyRequest request, CancellationToken ct = default);`
     - `Task<AnomalyDetectionOutcome> EvaluateBai2LineAnomalyAsync(Bai2LineAnomalyRequest request, CancellationToken ct = default);`
3. **Infrastructure Adapters & Resilience:**
   - Implemented in `Docketing.Infrastructure`, `Payments.Infrastructure`, and `OpsAudit.Infrastructure` using typed `HttpClient` (`IHttpClientFactory`) + `Microsoft.Extensions.Http.Resilience` (bounded timeout + circuit breaker + no retry on non-idempotent side effects; safe retry only on read-only stateless ML scoring `GET`/`POST` with strict timeout budget).
   - Every outbound HTTP call forwards `X-Tenant-Id` and `X-Correlation-Id` (never raw card PANs, bank account numbers, or PII beyond minimal structured features).

### 3.4 Dataset Strategy & Strict ML Hygiene

Because this repository is a reference prototype without real customer IP portfolios, **high-fidelity deterministic synthetic datasets** are a first-class engineering asset:

- **Deterministic Seeded Generation (`seed = 42` default):** Every dataset generator emits reproducible CSV/Parquet files + ground-truth labels + data dictionary JSON, aligned 1:1 with `DeterministicDeadlineCalculator` rules (`US-3.5YR/7.5YR/11.5YR`, `EP-YR-03..20`, `TM-10YR`) and `FeeScheduleCalculator` fee tables (`$2,000`, `$3,760`, `$7,700`, `$1,200`, `$950`, `$525`, `$150` agent/service fees, `$25.00` variance tolerance).
- **Realistic Imperfections & Edge Cases Injected:**
  - *PDFs:* Mix of clean vector PDFs (60%), slightly skewed/low-DPI scanned PDFs with OCR noise (25%), ambiguous date formats (`03/04/2024` US vs. EU), multi-page Office Actions with distractor dates (priority date vs. filing date vs. grant date), and corrupted/unreadable PDFs (5%) to verify low-confidence routing.
  - *Renewal ROI:* Realistic missingness (e.g., missing `filing_date` or missing product-line tag—explicitly encoded with missingness indicator flags rather than silently dropped), class imbalance (~75% `PAY` / ~25% `LAPSE`), and temporal drift across grant years (2008–2025).
  - *Payment Anomalies:* Severe class imbalance (~1.5%–3.0% anomalies) across 5 explicit anomaly archetypes: (1) sub-tolerance `$18–$24.99` agent fee creep, (2) FX rate spikes `> 3σ`, (3) Positive Pay payee-name typosquatting (`USPTO` vs `USPT0`), (4) abnormal NACHA batch size/velocity spikes, and (5) unexplained BAI2 debit lines.
- **Mandatory ML Best Practices Enforced in Training Pipelines:**
  - **Strict Featurization Ordering:** Perform **chronological train / validation / test splits** *before* fitting any encoder, imputer, scaler, or historical aggregation (zero data leakage).
  - **Baseline-First Benchmarking:** Always train and report (1) a naive baseline (majority class / static `$25` rule), (2) a simple linear baseline (`LogisticRegression` / Z-score), and (3) candidate GBDT/ensemble models (`LightGBM`, `XGBoost`, `IsolationForest`) on identical splits with 5-fold time-series/stratified CV and **bootstrapped 95% confidence intervals**.
  - **Slice-Based Error Analysis:** Break down metrics by `jurisdiction` (`US`, `EP`, `GB`, `JP`, `OTHER`), `pto_channel` (`API_REST`, `BULK_CSV`, `LOCAL_AGENT`), `asset_type`, and PDF scan quality (`clean` vs. `scanned_noisy`).

### 3.5 Evaluation Metrics & Quality Gates

| Use Case | Primary Business Metric | Secondary Statistical & Calibration Metrics | Hard Release Gate (Exit Criteria) |
|---|---|---|---|
| **1. AI Docketing (PDF Extraction)** | **End-to-End Missed-Deadline Rate: `0.00%`** (with `UNVERIFIED` human gate); Raw `grant_date` exact-match error `< 2.0%` on clean PDFs | Per-field Exact-Match F1 (`official_number`, `jurisdiction`, `grant_date`), Calibration (`ECE < 0.03`), Low-Confidence Recall (`>= 95%` of extraction errors flagged `< threshold`) | `100%` of extracted events land in `UNVERIFIED`; `>= 95%` of corrupted/ambiguous PDFs routed to `LOW_CONFIDENCE_REVIEW_REQUIRED` |
| **2. Renewal ROI Scoring** | **Asymmetric Regret / Net Portfolio Savings** (False-Lapse penalty weighted `10x` False-Pay) | **PR-AUC**, **ROC-AUC**, **Brier Score**, **ECE (`< 0.04`)**, Precision@Top-15% `LAPSE` recommendations | Beats Logistic Regression baseline on PR-AUC (non-overlapping 95% CI) AND False-Lapse rate on high-value patents `< 2.0%` |
| **3. Payment & Recon Anomaly Detection** | **Pre-Settlement Catch Rate** (anomalies flagged before `BankCutoffWindow` / disbursement) | **PR-AUC**, **Recall @ <= 2.0% False Positive Rate** (prevents Ops alert fatigue), per-archetype recall (fee creep, FX, Positive Pay, BAI2) | Beats static `$25` / Z-score baseline on sub-tolerance fee creep & Positive Pay spoofing; `p95` inference latency `< 50 ms` |

### 3.6 Model Versioning, Governance & Reproducibility

- **Immutable Artifact Bundles:** Every trained model publishes to `artifacts/models/<model_name>/v<major>.<minor>.<patch>/` containing:
  - Serialized model + calibrator (`joblib` / `onnx`)
  - `feature_schema.json` (strict column names, dtypes, missing-value policy, valid categories)
  - `training_metadata.json` (git commit SHA, dataset SHA-256, random seed, training timestamp, hardware profile)
  - `eval_report.json` (metrics, 95% CIs, confusion matrix, slice metrics, calibration bins)
  - `manifest.sha256` (verified by `ml-service` at startup before loading—fails closed on checksum mismatch)
- **Local vs. AKS Registry Parity:**
  - Local Mac dev: Local filesystem + optional local **MLflow** tracking (`mlruns/` SQLite).
  - Azure / AKS staging & prod: Versioned model bundles baked into immutable container images or pulled from private Azure Blob Storage container (`ip-ml-models`) via AKS Workload Identity (zero static keys).
- **Full Auditability:** Every `.NET` prediction response stores `ModelName`, `ModelVersion`, `EvaluatedAtUtc`, and `ReasonSummary` in its module table and emits an `ops.audit_entries` record whenever a human acts on or overrides an ML recommendation.

### 3.7 Fallback & Graceful Degradation Behavior

Core statutory docketing, payment approvals, and 3-way reconciliation **must never fail or stall** if `services/ml-service/` is offline, slow, or returning `5xx`:

| Port Interface | Timeout & Circuit Breaker Policy | Fallback Outcome When `ml-service` Is Unavailable | Impact on Golden Business Rules |
|---|---|---|---|
| `IDocumentExtractionService` | `15s` timeout; open circuit after 5 consecutive failures for `30s` | Returns `ExtractionOutcome.Unavailable("ML_SERVICE_UNAVAILABLE")`. PDF upload (`BR-09`) succeeds normally; UI displays manual entry form without AI pre-fill; `DeterministicDeadlineCalculator` still runs on manual entry. | **Zero impact.** Deadlines still `UNVERIFIED` until human verification. |
| `IRenewalScoringService` | `2s` timeout; open circuit after 5 consecutive failures for `30s` | Returns `RenewalRoiOutcome.Unavailable(...)`. `RenewalOrder` quote (`BR-03`) displays full itemized `FeeScheduleCalculator` breakdown with badge `"AI ROI Score Unavailable — Manual Decision Required"`. | **Zero impact.** IP Manager + Finance gates unchanged. |
| `IAnomalyDetectionService` | `1.5s` timeout; open circuit after 5 consecutive failures for `30s` | Returns `AnomalyOutcome.FallbackDeterministicOnly(...)`. Existing deterministic guardrails (`FeeScheduleCalculator.ExceedsTolerance > $25`, `ThreeWayCashReconciliationEngine` 4-pass rules, `PositivePayException` fail-closed cutoff watchdog) remain 100% active; emits structured warning metric + health degradation signal. | **Zero impact.** Never auto-approves, never auto-retries, never bypasses 3-way reconciliation. |

### 3.8 Local Docker Compose ↔ Azure/AKS Parity

- **Local Development (`infra/docker-compose.yml`):** Add `ml-service` container on port `8095` (`http://localhost:8095`, healthcheck `GET /health/ready`), configurable via `MlService__BaseUrl` in `Host.Api`. Developers training or experimenting with Apple Silicon MLX can point `MlService__BaseUrl=http://localhost:8095` at their native macOS `uvicorn` process instead of Docker.
- **Azure / AKS (`infra/helm/ip-platform/`):** Add `templates/ml-service-deployment.yaml` (ClusterIP service only—no public ingress; `runAsNonRoot: true`, `runAsUser: 1654`, `readOnlyRootFilesystem: true`, `CPU` requests `250m`/limits `1000m`, `Memory` requests `512Mi`/limits `1Gi`, HPA on CPU/latency, optional Azure Key Vault CSI mount if `gemini_api` fallback is enabled).

---

## 4. Phased Implementation Roadmap (Vertical Slices)

Each vertical slice follows `.agents/skills/01-planner/references/task-template.md` and must pass the full 5-gate delivery loop (`01-planner` → `02-builder` → `03-reviewer` → `04-qa` → `05-deployer`).

---

### ML Slice 1: Local Mac Training, Synthetic Datasets & Evaluation Harness *(Start Here)*

#### Slice ID & BRD Mapping
- **Slice**: `ML Slice 1: Local Mac Synthetic Datasets, Training Pipelines & Evaluation Harness`
- **BRD IDs**: `BR-02`, `BR-03`, `BR-07`, `BR-09`, `BR-12` *(Phase 2 ML Foundation)*

#### 1. Domain Layer (Pure .NET 11)
- *No `.NET` production changes in Slice 1* (pure Python 3.14 ML foundation under `services/ml-service/`, keeping risk isolated before touching the monolith).
- Domain invariants mirrored in Python synthetic generators:
  - Exact `DeterministicDeadlineCalculator` schedules (`US-3.5YR/7.5YR/11.5YR`, `EP-YR-03..20`, `TM-10YR`).
  - Exact `FeeScheduleCalculator` minor-unit fee schedules & `2_500L` (`$25.00`) variance tolerance.
  - All probabilities/scores exported with integer basis-point representation (`0..10_000`) alongside raw calibrated probabilities in evaluation reports.

#### 2. Application Layer (Use Cases & Ports)
- Python offline ML pipelines in `services/ml-service/src/ml_service/`:
  - `datasets/generate_pdf_grants.py`: Generates 500–2,000 synthetic Patent Grant / Office Action PDFs (clean + scanned/noisy + ambiguous dates + ground-truth JSON).
  - `datasets/generate_renewal_roi.py`: Generates 50,000+ chronological patent renewal rows with realistic missingness and payoff outcomes.
  - `datasets/generate_payment_anomalies.py`: Generates 100,000+ PTO/Positive Pay/NACHA/BAI2 records with 5 labeled anomaly archetypes.
  - `training/train_renewal_roi.py`: Chronological split → preprocessing fit on train only → Naive & Logistic Regression baselines vs. LightGBM & XGBoost → Isotonic calibration → SHAP top features → versioned artifact export (`v1.0.0`).
  - `training/train_anomaly_detector.py`: Chronological split → Z-score baseline vs. IsolationForest + LightGBM ensemble → calibrated threshold tuning at `<= 2%` FPR → versioned artifact export (`v1.0.0`).
  - `training/evaluate_extraction.py`: Benchmarks `local_ocr_layout` extractor against synthetic PDFs, outputting per-field F1, missed-deadline rate, and calibration curve.

#### 3. Infrastructure & API
- Python 3.14 project scaffold using `uv` (`services/ml-service/pyproject.toml`, `uv.lock`, `Makefile` / CLI commands for local Mac execution).
- Local file-backed versioned model registry (`artifacts/models/<name>/v1.0.0/` with `manifest.sha256` and `eval_report.json`).
- *No EF Core migrations, MassTransit changes, or REST endpoints yet* (deferred cleanly to ML Slice 2).

#### 4. Angular 22 UI
- *None in ML Slice 1* (evaluation reports inspected via generated markdown/JSON summaries in `services/ml-service/artifacts/reports/`).

#### 5. Verification & Exit Gate
- **Unit Tests (`pytest`):**
  - Deterministic seed reproducibility test (same seed produces byte-identical synthetic CSV hashes).
  - Zero-leakage pipeline test (asserting scaler/encoder transformers are fitted strictly on training indices and temporal test split dates are strictly greater than train dates).
  - Schema & basis-point bounds test (`0 <= score_bps <= 10_000`).
- **Integration / Model Quality Gate Tests:**
  - End-to-end local Mac smoke training run completes in `< 5 minutes` on Apple Silicon CPU/MPS and passes all hard release gates in Section 3.5 (beats baselines with 95% CI, `ECE < 0.04`, `manifest.sha256` verification passes).
- **Manual Acceptance Check:**
  - Review generated `eval_report.json` + slice error analysis (by jurisdiction, channel, and clean vs. scanned PDFs) and confirm hardware memory usage stays well within 16GB Unified Memory.

---

### ML Slice 2: FastAPI Inference Service, Docker Compose Parity & `.NET` Resilient Port Contracts

#### Slice ID & BRD Mapping
- **Slice**: `ML Slice 2: FastAPI Serving Layer, Docker Compose Parity & .NET Clean Architecture Ports`
- **BRD IDs**: `BR-02`, `BR-03`, `BR-07`, `BR-12` *(Platform Integration Infrastructure)*

#### 1. Domain Layer (Pure .NET 11)
- Aggregates / Entities: *None* (Value Objects only).
- Value Objects (in `IpPlatform.BuildingBlocks.Domain`):
  - `ConfidenceScore` (`int BasisPoints`, `0..10_000`, zero `float`/`double`).
  - `RiskScore` (`int BasisPoints`, `0..10_000`, `RiskTier` enum: `LOW`, `MEDIUM`, `HIGH`, `CRITICAL`).
- Invariants / Rules Enforced:
  - Strict integer basis-point bounds (`< 0` or `> 10_000` throws `DomainException`).
  - Zero `float`/`double` properties verified by existing `NetArchTest` suite.

#### 2. Application Layer (Use Cases & Ports)
- Commands / Queries (MediatR): *None yet* (ports + DTO contracts only; wired to commands in Slices 3–5).
- Port Interfaces:
  - `IDocumentExtractionService` (`Docketing.Application.Ports`).
  - `IRenewalScoringService` (`Payments.Application.Ports`).
  - `IAnomalyDetectionService` (`BuildingBlocks.Application.Abstractions`).
- Fallback contract types: Explicit `IsAvailable` / `FallbackReason` status on every outcome DTO so callers degrade gracefully.

#### 3. Infrastructure & API
- Python 3.14 FastAPI app (`services/ml-service/src/ml_service/main.py`):
  - `GET /health/live`, `GET /health/ready` (verifies model registry loaded + SHA-256 checksums valid).
  - `POST /v1/extract`, `POST /v1/score-renewal`, `POST /v1/detect-anomaly`.
  - Middleware enforcing `X-Tenant-Id` and `X-Correlation-Id` headers on all `/v1/*` routes; stateless request processing.
- `.NET 11` Infrastructure adapters (`HttpMlDocumentExtractionAdapter`, `HttpMlRenewalScoringAdapter`, `HttpMlAnomalyDetectionAdapter`) registered via `IHttpClientFactory` + `Microsoft.Extensions.Http.Resilience` timeouts & circuit breakers.
- `infra/docker-compose.yml`: Add `ml-service` container (`:8095`) + `MlServiceHealthCheck` (optional non-blocking degraded check in `Host.Api`).
- *EF Core Migrations:* None in Slice 2.

#### 4. Angular 22 UI
- *None in ML Slice 2* (optional health status indicator on Ops header if desired).

#### 5. Verification & Exit Gate
- **Unit Tests:**
  - `.NET` unit tests for `ConfidenceScore` and `RiskScore` boundary validation.
  - `NetArchTest` (`DependencyRuleTests`) extended to assert `Docketing.Application` and `OpsAudit.Application` also never reference `System.Net.Http`, and zero `float`/`double` properties exist on new ML DTOs/Value Objects.
  - FastAPI `TestClient` tests covering valid payloads, missing `X-Tenant-Id` (`400`), malformed PDFs (`422`), and checksum-tampered model fail-closed startup.
- **Integration / Failure-Mode Tests:**
  - Testcontainers / WireMock failure tests proving HTTP timeout, `503 Service Unavailable`, and connection refused return clean `Unavailable` fallback outcomes without throwing unhandled exceptions or blocking MVP workflows.
- **Manual Acceptance Check:**
  - `docker compose -f infra/docker-compose.yml up -d ml-service` starts cleanly; `curl http://localhost:8095/health/ready` reports loaded model versions `v1.0.0`.

---

### ML Slice 3: AI Docketing & PDF Field Extraction (`Docketing` BC + Angular 22 UI)

#### Slice ID & BRD Mapping
- **Slice**: `ML Slice 3: AI-Assisted PDF Field Extraction with Mandatory UNVERIFIED Human Review`
- **BRD IDs**: `BR-02`, `BR-09` *(Phase 2)*

#### 1. Domain Layer (Pure .NET 11)
- Aggregates / Entities (`Docketing.Domain`):
  - `DocumentExtractionResult` (scoped by `TenantId`, linked to `DocumentAttachmentId`, stores extracted candidate fields, per-field `ConfidenceScore`, `ExtractionStatus`: `PENDING_REVIEW | ACCEPTED_TO_ASSET | REJECTED | UNAVAILABLE`, `ModelName`, `ModelVersion`, `ReviewerActorId`, `ReviewedAtUtc`).
- Value Objects:
  - `ExtractedFieldProposal` (`FieldName`, `ProposedValue`, `ConfidenceScore`, `PageNumber`, `RequiresHumanReview`).
- Invariants / Rules Enforced:
  - Extracted data **cannot** create a `VERIFIED` `DocketEvent`; creating an `IpAsset` from an extraction still invokes `DeterministicDeadlineCalculator.CalculateInitialEvents(...)` producing `VerificationStatus.UNVERIFIED` events only.
  - Cross-tenant `DocumentAttachmentId` lookup strictly rejected (`404`/`403`).

#### 2. Application Layer (Use Cases & Ports)
- Commands / Queries (MediatR):
  - `ExtractDocumentFieldsCommand` / Handler (reads PDF via `IFileStorageService`, calls `IDocumentExtractionService`, persists `DocumentExtractionResult` + audit entry via `IDocketingUnitOfWork`).
  - `GetDocumentExtractionQuery` / Handler (tenant-scoped retrieval).
- Port Interfaces:
  - `IDocumentExtractionResultRepository` (`Docketing.Application.Ports`), consuming `IDocumentExtractionService`.

#### 3. Infrastructure & API
- EF Core 11 Migration (`docketing` schema): `docketing.document_extraction_results` table with mandatory `tenant_id` index & EF Core global tenant query filter.
- MassTransit Messages / Outbox: Optional `DocumentExtractionCompletedIntegrationEvent` (audit/telemetry only; synchronous HTTP UX with graceful fallback for MVP Phase 2).
- REST Endpoints (`DocketingEndpoints.cs`):
  - `POST /api/v1/documents/{id}/extract` (`IP_MANAGER` role).
  - `GET /api/v1/documents/{id}/extraction` (`IP_MANAGER`, `PLATFORM_OPS` roles).
- Pluggable optional `gemini_api` provider in `services/ml-service/` enabled only when `ML_EXTRACTOR_BACKEND=gemini_api` (or `hybrid_fallback`) and `GEMINI_API_KEY` is configured.

#### 4. Angular 22 UI
- Feature Route & Components (`src/app/features/portfolio/`):
  - Standalone Signal Forms review panel on "Add Asset from Patent Grant PDF" flow: displays extracted fields with color-coded confidence badges (`>= 95%` green, `< 95%` amber `"Verify Manually"`), page provenance snippet, and side-by-side warning if an ML-proposed deadline conflicts with deterministic rules.
- Role Access: `IP_MANAGER` (and `COMPANY_ADMIN` read-only).

#### 5. Verification & Exit Gate
- **Unit Tests:**
  - Domain tests verifying `DocumentExtractionResult` tenant isolation, low-confidence threshold flagging, and guarantee that resulting `DocketEvent`s remain `UNVERIFIED`.
- **Integration / Failure-Mode Tests:**
  - End-to-end test: Upload synthetic Grant PDF → `POST /api/v1/documents/{id}/extract` → create asset → assert `DocketEvent` is `UNVERIFIED` until `POST /api/v1/docket-events/{id}/verify`.
  - Failure-mode test: `ml-service` offline → extraction returns `UNAVAILABLE`, manual asset creation still succeeds cleanly.
  - Tenant-isolation test: Tenant B cannot call `/extract` or `/extraction` on Tenant A's `DocumentAttachment`.
- **Manual Acceptance Check:**
  - Upload a clean and a noisy synthetic US Patent Grant PDF in Angular 22 UI; verify low-confidence fields are flagged amber and require explicit IP Manager review before verification.

---

### ML Slice 4: Patent Renewal ROI & Abandonment Scoring (`Payments` BC + Angular 22 UI)

#### Slice ID & BRD Mapping
- **Slice**: `ML Slice 4: Advisory Patent Renewal ROI & Abandonment Scoring`
- **BRD IDs**: `BR-03`, `BR-12` *(Phase 2)*

#### 1. Domain Layer (Pure .NET 11)
- Aggregates / Entities (`Payments.Domain`):
  - `RenewalRoiAssessment` (scoped by `TenantId`, linked to `RenewalOrderId`, stores `ConfidenceScore RoiScore`, `RoiRecommendation` enum `RECOMMEND_PAY | RECOMMEND_REVIEW | RECOMMEND_LAPSE`, `long CumulativeRemainingCostMinorUnits`, `string Currency`, `TopDriversJson` [SHAP explanations], `ModelName`, `ModelVersion`, `ScoredAtUtc`).
- Value Objects:
  - Uses `Money` (integer minor units) and `ConfidenceScore` (integer bps).
- Invariants / Rules Enforced:
  - Strictly advisory: `RenewalRoiAssessment` holds **no** state-mutation path to `RenewalOrder.Instruct(...)` or `RenewalOrder.Approve(...)` (Golden Rule #1).
  - Never conflates pass-through PTO/agent fees with platform service fees (Golden Rule #5).

#### 2. Application Layer (Use Cases & Ports)
- Commands / Queries (MediatR):
  - `ScoreRenewalOrderCommand` / Handler (assembles deterministic cost trajectory from `FeeScheduleCalculator` + order metadata, calls `IRenewalScoringService`, persists `RenewalRoiAssessment` + writes `ops.audit_entries` record via `IPaymentsUnitOfWork`).
  - `GetRenewalRoiAssessmentQuery` / Handler (tenant-scoped).
- Port Interfaces:
  - `IRenewalRoiAssessmentRepository` (`Payments.Application.Ports`), consuming `IRenewalScoringService`.

#### 3. Infrastructure & API
- EF Core 11 Migration (`payments` schema): `payments.renewal_roi_assessments` table with `tenant_id` global query filter and unique index on `(tenant_id, renewal_order_id, model_version)`.
- MassTransit Messages / Outbox: Optional async scoring triggered after `RenewalOrderCreated` (never blocks quote generation).
- REST Endpoints (`PaymentsEndpoints.cs`):
  - `POST /api/v1/renewals/{id}/score-roi` (`IP_MANAGER`, `FINANCE_APPROVER`).
  - `GET /api/v1/renewals/{id}/roi` (`IP_MANAGER`, `FINANCE_APPROVER`).

#### 4. Angular 22 UI
- Feature Route & Components (`src/app/features/renewals/`):
  - Standalone `RenewalRoiBadgeComponent` & expandable SHAP explanation popover on the Renewals Decision Workbench (`PAY` vs. `LAPSE` quote card), formatted with `MoneyPipe` for remaining annuity cost projection and explicit disclaimer `"Advisory ML Estimate — Human Approval Required"`.
- Role Access: `IP_MANAGER` and `FINANCE_APPROVER`.

#### 5. Verification & Exit Gate
- **Unit Tests:**
  - Domain tests verifying `RenewalOrder` remains `ESTIMATED` after ROI scoring (cannot auto-instruct `PAY` or `LAPSE`) and `NetArchTest` passes with zero `float`/`double`.
- **Integration / Failure-Mode Tests:**
  - End-to-end test: Verified docket → `ESTIMATED` order → `POST /api/v1/renewals/{id}/score-roi` returns calibrated recommendation + SHAP drivers → IP Manager still must `Instruct` and Finance must `Approve`.
  - Failure-mode test: `ml-service` timeout returns graceful `UNAVAILABLE` without breaking `/api/v1/renewals` listing or quote display.
- **Manual Acceptance Check:**
  - Compare a Year 3.5 core multi-jurisdiction patent (`RECOMMEND_PAY`) vs. a Year 11.5 standalone non-core patent (`RECOMMEND_LAPSE` / `RECOMMEND_REVIEW`) in the Angular 22 Renewals view and inspect SHAP explanations.

---

### ML Slice 5: Pre-Settlement Payment & Reconciliation Anomaly Detection (`OpsAudit` + `Payments` + AKS Packaging)

#### Slice ID & BRD Mapping
- **Slice**: `ML Slice 5: Payment, Positive Pay & BAI2 Anomaly Detection + AKS Helm Deployment`
- **BRD IDs**: `BR-07`, Slices 5–8 *(Phase 2)*

#### 1. Domain Layer (Pure .NET 11)
- Aggregates / Entities:
  - Extend `ExceptionCategory` enum (`OpsAudit.Domain.Enums.OpsEnums.cs`) with:
    - `ML_FEE_ANOMALY`
    - `ML_FX_SPIKE`
    - `ML_POSITIVE_PAY_RISK`
    - `ML_ACH_DEBIT_ANOMALY`
  - New `AnomalyAssessmentRecord` entity (`OpsAudit.Domain`, `ops` schema) recording `TenantId`, `TargetEntityType`, `TargetEntityId`, `RiskScore`, `RiskTier`, `ModelName`, `ModelVersion`, `ReasonCodesJson`, `LinkedExceptionTicketId`, `EvaluatedAtUtc`.
- Invariants / Rules Enforced:
  - High/Critical anomaly **opens an `ExceptionTicket`** with SLA priority calculated by `SlaPriorityCalculator` and routes to Ops/Finance—never auto-retries, never auto-approves Positive Pay `PAY`, never skips Leg 3 receipt confirmation (Golden Rules #1–#4).

#### 2. Application Layer (Use Cases & Ports)
- Commands / Queries (MediatR):
  - Pre-settlement & reconciliation anomaly evaluation hooks invoked from:
    - `ReconcileReceiptCommand` / `PtoTransaction` fee variance check (catches sub-tolerance `$18–$24.99` agent creep & FX spikes).
    - `IngestPositivePayExceptionsCommand` (ranks payee-spoofing & serial anomalies before `BankCutoffWindow`).
    - `IngestBai2StatementCommand` (scores unexplained BAI2 debits & batch settlement outliers).
  - `ListAnomalyAssessmentsQuery` (`OpsAudit.Application`, tenant-scoped).
- Port Interfaces:
  - Consumes `IAnomalyDetectionService` (`BuildingBlocks.Application.Abstractions`) and `IExceptionTicketService`.

#### 3. Infrastructure & API
- EF Core 11 Migration (`ops` schema): `ops.anomaly_assessments` table with `tenant_id` global query filter and immutable audit logging.
- REST Endpoints (`OpsEndpoints` / `PaymentsEndpoints`):
  - `GET /api/v1/ops/anomalies` (`PLATFORM_OPS`, `FINANCE_APPROVER`).
- Deployment & AKS Packaging (`05-deployer`):
  - `infra/helm/ip-platform/templates/ml-service-deployment.yaml` (ClusterIP service, non-root `uid 1654`, CPU-only resource bounds, optional Key Vault CSI secret ref).
  - `infra/helm/ip-platform/values.yaml` & `values-sandbox.yaml`: `mlService` configuration block.
  - `infra/k8s/local-minikube.yaml`: Add `ml-service` Deployment + Service for local Kubernetes parity.
  - Update `README.md` with local `ml-service` setup, training commands, and port `8095`.

#### 4. Angular 22 UI
- Feature Route & Components (`src/app/features/ops/`):
  - Enhance Ops Exception Queue with `ML Risk` badge (`CRITICAL` / `HIGH` / `MEDIUM`), anomaly score percentage, and top reason codes (e.g., `"Sub-tolerance local agent fee creep (5 consecutive items)"`, `"Payee Levenshtein anomaly vs. issued payee"`).
- Role Access: `PLATFORM_OPS` and `FINANCE_APPROVER`.

#### 5. Verification & Exit Gate
- **Unit Tests:**
  - Domain & engine tests verifying deterministic `ThreeWayCashReconciliationEngine` and `PositivePayException` fail-closed cutoff behavior remain intact regardless of ML score.
  - `NetArchTest` passes (confirming `Payments` still has zero reference to `OpsAudit`).
- **Integration / Mock PTO & Bank Failure Tests:**
  - Inject sub-tolerance local agent fee creep, Positive Pay payee-name spoofing, and unexplained BAI2 debit → verify `ops.anomaly_assessments` + `ops.exception_tickets` (`ML_*` category) are created atomically with audit logs.
  - Failure-mode test: `ml-service` down during `IngestPositivePayExceptionsCommand` and `IngestBai2StatementCommand` → deterministic Pass 1–4 reconciliation and Positive Pay fail-closed auto-RETURN still succeed `100%`.
  - Helm template lint (`helm lint infra/helm/ip-platform`) + `docker compose config` validation.
- **Manual Acceptance Check:**
  - Trigger simulated `FEE_VARIANCE` and Positive Pay payee mismatch in local stack; verify the anomaly ticket appears in the Angular 22 Ops Queue with risk score, reason codes, and SLA priority, and that resolving it writes an immutable `ops.audit_entries` record.

---

## 5. Open Decisions Before Starting `02-builder` (ML Slice 1)

Before proceeding to implementation of **ML Slice 1**, please confirm:

1. **Local Mac Memory Profile:** Are you running on **16GB** or **32GB+** Apple Silicon Unified Memory? *(Slice 1 defaults to lightweight CPU/MPS tabular + `PyMuPDF`/`Tesseract` so it runs smoothly even on 16GB; if 24GB–32GB+, we can optionally include an MLX 4-bit VLM experiment script for Use Case 1).*
2. **Gemini API Tier-2 Fallback:** Should Slice 3 include the optional `gemini_api` provider adapter (disabled by default behind `ML_EXTRACTOR_BACKEND=local_ocr_layout`), or keep `services/ml-service/` 100% offline-only initially?
3. **Approval to Begin ML Slice 1 (`02-builder`):** Confirm if you want to proceed with implementing **ML Slice 1** (Python 3.14 `services/ml-service/` synthetic dataset generators, local Mac training scripts, evaluation harness, and `pytest` suite) as the next step.
