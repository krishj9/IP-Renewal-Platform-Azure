# Vertical Slice Plan — ML Use Case 1: AI Docketing & PDF Field Extraction

> **Shared Foundation:** Builds on [ml-00-platform-and-m1-pro-16gb-strategy.md](ml-00-platform-and-m1-pro-16gb-strategy.md) and extends [slice-02-docketing-and-documents.md](slice-02-docketing-and-documents.md).
> **Hardware Target:** Apple M1 Pro (10-core CPU: 8P + 2E, 16-core GPU, **16GB Unified Memory**).

---

## Slice ID & BRD Mapping
- **Slice**: `ML-01: AI Docketing & PDF Field Extraction with Mandatory UNVERIFIED Human Review`
- **BRD IDs**: `BR-02` (Asset & Deadline Tracking), `BR-09` (Document Attachments — Phase 2 AI/OCR extension)
- **Bounded Context**: `Docketing` (`docketing` PostgreSQL schema), writing immutable audit records into `ops.audit_entries` via `IAuditEntryWriter` + `AuditSaveChangesInterceptor`.
- **Status**: **PLANNED** (`01-planner` ready for review).

---

## 0. ML Architecture & M1 Pro (16GB / 10-Core) Training Strategy

### Business Problem & Scope
IP Managers upload Patent Grant Certificates, Trademark Registration Certificates, and Office Action PDFs (`DocumentAttachment`, max `20 MB`, validated SHA-256). Manual transcription of `official_number`, `jurisdiction`, `grant_date`, `filing_date`, `asset_type`, and `title` is error-prone—and a single misread date (e.g., swapping `03/04/2024` US vs. EU date format or confusing publication date with grant date) risks a missed statutory renewal deadline.

### Extraction Strategy Tuned for M1 Pro 16GB RAM

Because **16GB Unified Memory** leaves ~10.5 GB free standalone (or ~5.5 GB alongside Docker + `.NET` + `Angular`), fine-tuning 7B–11B Vision-Language Models locally is **explicitly excluded** to prevent macOS swap thrashing. Instead, `services/ml-service/` implements a clean pluggable `DocumentExtractorBackend` protocol:

| Tier / Backend | Stack & Memory Footprint on M1 Pro 16GB | Latency (Per PDF) | Best For | Default? |
|---|---|---|---|---|
| **Tier 1: `local_ocr_layout`** | `PyMuPDF` (`fitz`) text/block extractor + `Tesseract` OCR fallback (only on image-only pages, capped at `4–6` CPU threads) + jurisdiction-aware regex/layout parser + `LightGBM` per-field confidence calibrator (`< 1.5 GB` peak RAM) | `0.15–0.5s` (digital PDF) · `1.5–3.5s` (scanned PDF) | Digital USPTO/EPO/UKIPO grants, clean scans, offline CI/CD, Docker Compose & AKS CPU pods | **YES (Default)** |
| **Tier 1B (Optional Local MPS Experiment): `local_layoutlmv3`** | Fine-tuned `LayoutLMv3-base` (`~125M` params) on PyTorch MPS (`batch_size=2`, `grad_accum=8`, `fp16`, **stop Docker Desktop during training**, peak `~5.0–5.5 GB` RAM; ~15–25 min for 1,500 synthetic docs) | `0.8–1.8s` on MPS / `2–4s` ONNX CPU | Optional Phase 2B experiment if layout variance exceeds rule+calibrator F1 | Optional |
| **Tier 2 (Optional Cloud Escalation): `gemini_api`** | **Gemini API** (`gemini-2.5-flash` multimodal PDF input + strict JSON Schema structured output). Zero local training; `0 MB` local model VRAM. | `1.5–4.0s` network | Complex multi-page foreign/skewed Office Actions when Tier 1 returns `< 9_500` bps on critical fields *(tenant opt-in + feature flag)* | Disabled by default |

> **Why NOT Gemini Enterprise here?** Gemini Enterprise is an interactive corporate assistant/RAG platform—not a programmatic microservice extraction endpoint or custom model training platform. For complex scanned PDFs, calling the **Gemini API** directly behind `DocumentExtractorBackend` provides strict JSON schemas, zero lock-in, and full auditability.

### Synthetic Dataset Strategy (`services/ml-service/src/ml_service/datasets/generate_pdf_grants.py`)
- **Volume (M1 Pro 16GB-friendly):** `1,500` synthetic PDFs (`seed=42`, generates in ~90–150 seconds using `multiprocessing` with `workers=8`, disk footprint `< 250 MB`).
- **Realistic Document Mix:**
  - `60%` clean vector PDFs (`US` Patent Grants, `EP` B1 Specifications, `GB`/`DE`/`JP` notices, Trademark Registrations) rendered via `ReportLab` matching real layout structures (headers, INID codes `(11)` patent number, `(22)` filing date, `(45)` grant date, `(54)` title).
  - `25%` scanned/degraded PDFs (`pdf2image` + `Pillow`: 150 DPI rasterization, ±2.5° rotation, Gaussian noise, faint watermark/stamp overlays).
  - `10%` tricky edge cases: ambiguous `MM/DD/YYYY` vs `DD.MM.YYYY` dates, Office Actions with explicit 3-month response deadlines + distractor priority/publication dates.
  - `5%` corrupted/blank/unreadable PDFs (to verify low-confidence routing & graceful failure).
- **Chronological / Template-Grouped Splits:** Split by synthetic layout template family & grant year **before** fitting the `LightGBM` field-confidence calibrator so calibration accuracy reflects true unseen-template generalization.

### Per-Field Confidence Thresholds & Evaluation Gates
- **Calibrated Confidence Basis Points (`0..10_000`):**
  - Critical statutory fields (`official_number`, `jurisdiction`, `grant_date`, `filing_date`): `< 9_500` bps (`95.00%`) → `RequiresHumanReview = true`.
  - Descriptive fields (`title`, `asset_type`): `< 8_500` bps (`85.00%`) → `RequiresHumanReview = true`.
  - Any disagreement between an ML-extracted `proposed_deadline` and `DeterministicDeadlineCalculator` → mandatory `DEADLINE_CONFLICT` warning flag.
- **Hard Quality Gates:**
  - **End-to-End Missed-Deadline Rate:** `0.00%` (enforced structurally by mandatory `UNVERIFIED` human gate).
  - **Clean PDF Exact-Match F1:** `>= 98%` on `official_number`, `jurisdiction`, `grant_date`.
  - **Scanned/Noisy PDF Safety:** `>= 95%` of extraction errors receive `< 9_500` bps (high error-catching recall) with `ECE < 0.03`.
  - **Corrupted PDFs:** `100%` gracefully return `LOW_CONFIDENCE_REVIEW_REQUIRED` (zero unhandled 500s).

---

## 1. Domain Layer (Pure .NET 11)

**Project:** `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Domain/` *(Zero external NuGet packages; zero `float`/`double`)*

- **Aggregates / Entities:**
  - `DocumentExtractionResult` (`AggregateRoot<Guid>`):
    - `TenantId`, `DocumentAttachmentId`, `DocumentKind` (`PATENT_GRANT` | `TRADEMARK_CERTIFICATE` | `OFFICE_ACTION` | `UNKNOWN`), `Status` (`PENDING_REVIEW` | `ACCEPTED_TO_ASSET` | `REJECTED` | `UNAVAILABLE`).
    - `ModelName`, `ModelVersion`, `ExtractorBackend` (`local_ocr_layout` | `local_layoutlmv3` | `gemini_api`), `LatencyMs`.
    - `IReadOnlyCollection<ExtractedFieldProposal> Fields` (owned value collection).
    - `IReadOnlyCollection<ProposedDeadlineCandidate> ProposedDeadlines` (advisory notice dates extracted from PDF text, compared against `DeterministicDeadlineCalculator`).
    - `ReviewedByActorId?`, `ReviewedAtUtc?`, `CreatedAssetId?`, `CreatedAtUtc`.
- **Value Objects:**
  - `ExtractedFieldProposal`: `FieldName`, `ProposedValue?`, `ConfidenceScore` *(integer bps from `BuildingBlocks.Domain`)*, `PageNumber`, `BoundingBoxJson?`, `SourceSnippet?`, `RequiresHumanReview`.
  - `ProposedDeadlineCandidate`: `Label`, `ProposedDueDate`, `ConfidenceScore`, `ConflictsWithDeterministicRule`.
- **Invariants / Rules Enforced:**
  1. **Zero `float`/`double`:** All confidences use `ConfidenceScore` (`int BasisPoints`, `0..10_000`).
  2. **Tenant Isolation:** `TenantId` required and immutable; `DocumentAttachmentId` must belong to the same `TenantId`.
  3. **Mandatory `UNVERIFIED` Gate (BR-02):** `DocumentExtractionResult` can **never** construct a `VERIFIED` `DocketEvent`. Accepting an extraction draft invokes `IpAsset.Create(...)` + `DeterministicDeadlineCalculator.CalculateInitialEvents(...)`, which exclusively creates `VerificationStatus.UNVERIFIED` events requiring explicit human `VerifyDocketEventCommand`.
  4. **Immutable Provenance:** Original extracted values cannot be overwritten; human corrections are captured when creating the `IpAsset` and logged in `ops.audit_entries`.

---

## 2. Application Layer (Use Cases & Ports)

**Project:** `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Application/` *(Depends only on `Domain` & `BuildingBlocks.Application` — zero `System.Net.Http`)*

- **Port Interfaces (`Ports/`):**
  - `IDocumentExtractionService`:
    ```csharp
    public interface IDocumentExtractionService
    {
        Task<DocumentExtractionOutcome> ExtractFieldsAsync(
            DocumentExtractionRequest request,
            CancellationToken ct = default);
    }
    ```
  - `IDocumentExtractionResultRepository : IRepository<DocumentExtractionResult, Guid>` (`GetLatestByDocumentIdAsync(Guid tenantId, Guid documentAttachmentId, CancellationToken ct)`).
- **Commands / Queries (MediatR):**
  - `ExtractDocumentFieldsCommand` / Handler:
    - Requires `X-Tenant-Id` (`403`) and `X-Role: IP_MANAGER` (`403`).
    - Loads `DocumentAttachment` scoped by `tenant_id` (`404` if missing/cross-tenant).
    - Streams PDF bytes via `IFileStorageService.DownloadAsync(...)`.
    - Calls `IDocumentExtractionService.ExtractFieldsAsync(...)`.
    - Cross-checks any extracted `grant_date`/`jurisdiction`/`asset_type` against `DeterministicDeadlineCalculator` in memory to compute `ConflictsWithDeterministicRule`.
    - Persists `DocumentExtractionResult` + writes immutable `ops.audit_entries` (`DOCUMENT_FIELDS_EXTRACTED` or `DOCUMENT_EXTRACTION_UNAVAILABLE`) atomically via `IDocketingUnitOfWork`.
  - `GetDocumentExtractionQuery` / Handler (`IP_MANAGER`, `PLATFORM_OPS`, `COMPANY_ADMIN`; strict `tenant_id` filter).

---

## 3. Infrastructure & API

- **Python 3.14 ML Service (`services/ml-service/`):**
  - `providers/local_ocr_layout.py`: `PyMuPDF` + `Tesseract` + regex/INID parser + calibrated `LightGBM` confidence scorer (`artifacts/models/doc_extraction_calibrator/v1.0.0/`).
  - `providers/gemini_api.py`: Optional Tier-2 fallback (only active if `ML_EXTRACTOR_BACKEND=hybrid_fallback` or `gemini_api` AND `GEMINI_API_KEY` is provided via `.env` / Azure Key Vault CSI).
  - `POST /v1/extract`: Accepts multipart PDF + `document_kind` + `X-Tenant-Id` + `X-Correlation-Id`; returns JSON with per-field `confidence_bps` (`0..10_000`), `requires_human_review`, `page_number`, `bbox`, `model_version`, and `backend_used`.
- **`.NET 11` Infrastructure (`Docketing.Infrastructure`):**
  - `MlAdapters/HttpMlDocumentExtractionAdapter.cs`: Typed `HttpClient` + `Microsoft.Extensions.Http.Resilience` (`15s` timeout, circuit breaker). Returns `DocumentExtractionOutcome.Unavailable(...)` on timeout/`5xx`/offline—never throws unhandled errors.
  - **EF Core 11 Migration (`docketing` schema):**
    - Table `docketing.document_extraction_results` (`id`, `tenant_id`, `document_attachment_id`, `document_kind`, `status`, `model_name`, `model_version`, `extractor_backend`, `fields_json`, `proposed_deadlines_json`, `latency_ms`, `created_at_utc`, `reviewed_by_actor_id`, `reviewed_at_utc`, `created_asset_id`).
    - Fail-closed global query filter `HasQueryFilter(x => x.TenantId == _requestContext.TenantId)` + index on `(tenant_id, document_attachment_id)`.
- **REST Endpoints (`Host.Api/Endpoints/DocketingEndpoints.cs`):**
  - `POST /api/v1/documents/{id}/extract` (`IP_MANAGER`) → `200 OK` (with extraction draft or `UNAVAILABLE` graceful payload).
  - `GET /api/v1/documents/{id}/extraction` (`IP_MANAGER`, `PLATFORM_OPS`, `COMPANY_ADMIN`) → `200 OK` / `404`.

---

## 4. Angular 22 UI

- **Feature Route & Components (`frontend/src/app/features/portfolio/`):**
  - Extend Portfolio "Add Asset" drawer/form (Standalone Component + Angular 22 **Signal Forms**) with an optional **"Upload Patent Grant / OA PDF & Auto-Extract"** step:
    - Displays side-by-side extracted values with confidence pills (`>= 95%` green Verified-Confidence, `< 95%` amber `"Low Confidence — Verify Manually"`, missing red `"Not Found"`).
    - Shows page number & extracted text snippet tooltip for instant human verification.
    - Displays a prominent red banner if an ML-proposed deadline disagrees with deterministic rules (`DEADLINE_CONFLICT`).
    - Explicit note: *"Creating this asset generates UNVERIFIED deadlines; manual Verification is still required before renewal quoting."*
    - If `status === 'UNAVAILABLE'`, displays a non-blocking info banner and leaves all Signal Form fields editable for standard manual entry.
- **Role Access:** `IP_MANAGER` (upload, extract, accept into asset); `COMPANY_ADMIN` / `PLATFORM_OPS` (read-only view of extraction provenance).

---

## 5. Verification & Exit Gate

- **Python ML & Evaluation Tests (`pytest` on M1 Pro 16GB):**
  - Synthetic PDF generator reproducibility (`seed=42`) and memory ceiling check (`< 2.0 GB` peak RSS).
  - Evaluation harness asserts: clean PDF F1 `>= 98%`, noisy PDF error-flagging recall `>= 95%`, `ECE < 0.03`, corrupted PDFs return `100%` graceful `LOW_CONFIDENCE_REVIEW_REQUIRED`.
  - FastAPI `/v1/extract` contract tests (valid PDF, non-PDF rejected `422`, missing `X-Tenant-Id` rejected `400`).
- **`.NET 11` Unit & Architecture Tests:**
  - `Docketing.UnitTests`: `DocumentExtractionResult` confidence threshold routing, tenant-id guard, and proof that asset creation from extraction still yields `VerificationStatus.UNVERIFIED` `DocketEvent`s.
  - `IpPlatform.ArchitectureTests` (`NetArchTest`): Zero `float`/`double` properties, zero `System.Net.Http` in `Docketing.Application`, zero cross-module references.
- **Integration & Failure-Mode Tests (`Testcontainers`):**
  - Happy path: Upload clean synthetic US Grant PDF → `POST /api/v1/documents/{id}/extract` → verify `official_number`, `US`, `grant_date` extracted with high `ConfidenceScore` → create asset → assert `US-3.5YR/7.5YR/11.5YR` events are `UNVERIFIED` until explicit `POST /api/v1/docket-events/{id}/verify`.
  - Ambiguous/noisy PDF path: Assert low-confidence fields are flagged `RequiresHumanReview = true`.
  - Fallback path: `ml-service` unreachable/timeout → `/extract` returns `UNAVAILABLE`, audit entry recorded, manual asset creation succeeds cleanly.
  - Tenant isolation: Tenant B receives `404` calling `/extract` or `/extraction` on Tenant A's document.
- **Manual Acceptance Check:**
  - Upload both `docs/samples/sample-grant-certificate.pdf` and a noisy synthetic PDF in the Angular 22 Portfolio view; confirm confidence badges, human editability, and mandatory `Verify` click before any `RenewalOrder` is created.
