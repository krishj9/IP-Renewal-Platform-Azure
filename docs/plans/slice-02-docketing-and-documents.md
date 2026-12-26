# Vertical Slice Plan — Slice 2 (`BR-02` + `BR-09`)

## Slice ID & BRD Mapping
- **Slice**: `Slice 2: Portfolio, Deterministic Docketing & Document Attachments`
- **BRD IDs**: `BR-02` (Asset & Deadline Tracking), `BR-09` (Document Attachments)
- **Bounded Context**: `Docketing` (`docketing` PostgreSQL schema), writing immutable audit records into `ops.audit_entries` via existing `IAuditEntryWriter` + `AuditSaveChangesInterceptor` (zero direct coupling to `OpsAudit` or `Tenancy`).
- **Status**: **COMPLETED** (all 5 gates passed — see Gate Summary at bottom).

> [!NOTE]
> **Alignment with existing repo patterns**: Mirrors Slice 1 (`Tenancy`) conventions — `AggregateRoot<Guid>`, `IUnitOfWork`/`UnitOfWorkBase<TContext>`, `OutboxMessage`, fail-closed `HasQueryFilter` + explicit `tenant_id` repository predicates, `RequestContextMiddleware` (`X-Tenant-Id`, `X-Actor-Id`, `X-Role`), `ProblemDetails` error handling, and Angular 22 Signal Forms (`@angular/forms/signals`).

---

## 1. Domain Layer (Pure .NET 11)

**New Project**: `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Domain/`
*(Depends only on `IpPlatform.BuildingBlocks.Domain`; zero external NuGet packages.)*

### Files
- `IpPlatform.Modules.Docketing.Domain.csproj`
- `Enums/DocketingEnums.cs`
  - `AssetType`: `PATENT`, `TRADEMARK`
  - `AssetStatus`: `ACTIVE`, `LAPSED`, `EXPIRED`
  - `DocketEventType`: `MAINTENANCE_FEE`, `ANNUAL_RENEWAL`, `TRADEMARK_RENEWAL`
  - `VerificationStatus`: `UNVERIFIED`, `VERIFIED`
  - `DocumentOwnerType`: `ASSET`, `PTO_TRANSACTION`
- `ValueObjects/JurisdictionCode.cs`
  - Normalized uppercase 2-letter ISO/office code (`US`, `EP`, `JP`, `GB`, `DE`, `CN`, `WO`, etc.). Rejects empty/invalid format (`^[A-Z]{2}$`).
- `ValueObjects/DeadlineWindow.cs`
  - `DateOnly WindowOpenDate`, `DateOnly RawDueDate`, `DateOnly DueDate`, `DateOnly GraceEndDate`.
  - Enforces `WindowOpenDate <= DueDate <= GraceEndDate` and `RawDueDate <= DueDate`.
- `ValueObjects/RuleVersion.cs`
  - Immutable rule identifier (e.g., `US-PAT-MAINT-V1`, `EP-PAT-ANNUAL-V1`, `TM-RENEWAL-V1`), non-empty, max 40 chars.
- `Aggregates/IpAsset.cs` (`AggregateRoot<Guid>`)
  - Holds `TenantId`, `AssetType`, `JurisdictionCode`, `Title`, `OfficialNumber`, `FilingDate?`, `GrantDate`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`.
  - `IpAsset.Create(...)` factory validates non-empty `TenantId`, `Title`, `OfficialNumber`, `FilingDate <= GrantDate` (when provided), and raises `IpAssetCreatedDomainEvent`.
- `Aggregates/DocketEvent.cs` (`AggregateRoot<Guid>`)
  - Holds `TenantId`, `AssetId`, `EventType`, `WindowLabel`, `DeadlineWindow`, `RuleVersion`, `VerificationStatus` (`UNVERIFIED` → `VERIFIED`), `VerifiedByActorId?`, `VerifiedAtUtc?`, `CreatedAtUtc`.
  - `Verify(string actorId, DateTimeOffset verifiedAtUtc)` transitions `UNVERIFIED` → `VERIFIED`; throws `DomainException("ALREADY_VERIFIED", ..., 409)` if already verified. Raises `DocketEventVerifiedDomainEvent`.
- `Aggregates/DocumentAttachment.cs` (`AggregateRoot<Guid>`)
  - Holds `TenantId`, `OwnerType` (`ASSET` | `PTO_TRANSACTION`), `OwnerId`, `FileName`, `ContentType`, `FileSizeBytes`, `BlobUri`, `Sha256Hash`, `UploadedByActorId`, `UploadedAtUtc`.
  - Enforces `ContentType == "application/pdf"`, `FileSizeBytes > 0`, 64-char lowercase hex `Sha256Hash`, sanitized `FileName` (no path traversal characters), and non-empty `BlobUri`. Raises `DocumentAttachedDomainEvent`.
- `Services/DeterministicDeadlineCalculator.cs`
  - Pure, stateless, deterministic calculator taking `IpAsset` + `asOfDate` (`DateOnly`):
    - **U.S. Patent (`PATENT` + `US`) — `US-PAT-MAINT-V1`**: Calculates 3 windows from `grant_date`:
      - `US-3.5YR`: `grant_date + 42 months` (open: `grant_date + 36 months`, grace: `due + 6 months`)
      - `US-7.5YR`: `grant_date + 90 months` (open: `grant_date + 84 months`, grace: `due + 6 months`)
      - `US-11.5YR`: `grant_date + 138 months` (open: `grant_date + 132 months`, grace: `due + 6 months`)
      - Weekend rollover applied to `DueDate` and `GraceEndDate`: Saturday → +2 days (Monday), Sunday → +1 day (Monday).
    - **EP Patent (`PATENT` + `EP`) — `EP-PAT-ANNUAL-V1`**:
      - Anchor date: `filing_date ?? grant_date` (annual renewals run years 3–20).
      - Computes the next upcoming annual renewal window (`EP-YR-XX`, e.g., `EP-YR-03` .. `EP-YR-20`) strictly after `asOfDate` (or year 3 if freshly filed/granted), due on the last day of the anniversary month with weekend rollover (open: 12 months prior, grace: +6 months).
    - **Trademark (`TRADEMARK` + any jurisdiction) — `TM-RENEWAL-V1`**:
      - Calculates `TM-10YR`: `grant_date + 10 years` (open: `due - 6 months`, grace: `due + 6 months`), with weekend rollover.
    - **Fallback for other Patent jurisdictions (e.g., `JP`)**: Generates an initial annual renewal window `"{CC}-ANN-XX"` (`grant_date + N years`, rule `GENERIC-PAT-ANNUAL-V1`) with weekend rollover.
- `Events/DocketingDomainEvents.cs`
  - `IpAssetCreatedDomainEvent`, `DocketEventGeneratedDomainEvent`, `DocketEventVerifiedDomainEvent`, `DocumentAttachedDomainEvent`

### Invariants / Rules Enforced
1. Zero `float`/`double` properties anywhere in `Domain` or `Application`.
2. Every aggregate carries a non-empty `TenantId`.
3. `DocketEvent` is always created as `UNVERIFIED` — human verification is mandatory before downstream renewal quoting (`BR-02`).
4. Weekend rollover is deterministic and preserves `RawDueDate` alongside adjusted `DueDate`.
5. `DocumentAttachment` accepts only PDFs (`application/pdf`) with non-empty SHA-256 hash.

---

## 2. Application Layer (Use Cases & Ports)

**New Project**: `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Application/`
*(Depends only on `BuildingBlocks.Domain`, `BuildingBlocks.Application`, `Docketing.Domain`, `MediatR`, `FluentValidation`.)*

### Files
- `IpPlatform.Modules.Docketing.Application.csproj`
- `DocketingApplicationMarker.cs`
- `DocketingMappings.cs`
- `Ports/IFileStorageService.cs`
  ```csharp
  public sealed record StoredBlobResult(string BlobUri, string Sha256Hash, long FileSizeBytes);
  public sealed record DownloadedBlobResult(Stream Content, string ContentType, long FileSizeBytes);

  public interface IFileStorageService
  {
      Task<StoredBlobResult> UploadAsync(
          Guid tenantId,
          string ownerType,
          Guid documentId,
          Stream content,
          string contentType,
          CancellationToken ct = default);

      Task<DownloadedBlobResult?> DownloadAsync(
          Guid tenantId,
          string blobUri,
          CancellationToken ct = default);
  }
  ```
- `Ports/DocketingPorts.cs`
  - `IIpAssetRepository : IRepository<IpAsset, Guid>` (+ `ExistsByOfficialNumberAsync`, `ListByTenantAsync`)
  - `IDocketEventRepository : IRepository<DocketEvent, Guid>` (+ `ListByAssetIdsAsync`, `AddRangeAsync`)
  - `IDocumentAttachmentRepository : IRepository<DocumentAttachment, Guid>` (+ `ListByOwnersAsync`)
  - `IDocketingUnitOfWork : IUnitOfWork, IOutboxWriter`
- `Dtos/DocketingDtos.cs`
  - `IpAssetDto`, `DocketEventDto`, `DocumentAttachmentDto`, `CreateAssetResultDto`, `VerifyDocketEventResultDto`, `DownloadDocumentResultDto`
- `IntegrationEvents/DocketEventVerifiedIntegrationEvent.cs` (`IIntegrationEvent`)
  - Fields: `EventId`, `TenantId`, `DocketEventId`, `AssetId`, `AssetType`, `JurisdictionCode`, `WindowLabel`, `DueDate`, `GraceEndDate`, `RuleVersion`, `VerifiedByActorId`, `OccurredAtUtc`.
- `Commands/CreateAsset/CreateAssetCommand.cs`
  - Requires `X-Tenant-Id` (`403` if missing) and `X-Role: IP_MANAGER` (`403` otherwise).
  - Checks duplicate `(tenant_id, jurisdiction_code, official_number)` → `409 Conflict`.
  - Persists `IpAsset` + calculated `UNVERIFIED` `DocketEvent`s atomically via `IDocketingUnitOfWork`.
- `Commands/VerifyDocketEvent/VerifyDocketEventCommand.cs`
  - Restricted strictly to `X-Role: IP_MANAGER` (`403` otherwise) and requires `X-Tenant-Id`.
  - Loads `DocketEvent` scoped to `tenant_id` (`404` if missing or cross-tenant).
  - Calls `docketEvent.Verify(actorId, nowUtc)`.
  - Enqueues `DocketEventVerifiedIntegrationEvent` via `IOutboxWriter` (`docketing.outbox_messages`).
  - Commits aggregate update + `docketing.outbox_messages` + `ops.audit_entries` (`DOCKET_EVENT_VERIFIED`) in one atomic PostgreSQL transaction.
- `Commands/UploadDocument/UploadDocumentCommand.cs`
  - Allowed roles: `IP_MANAGER`, `PLATFORM_OPS` (`403` otherwise); requires `X-Tenant-Id`.
  - Validates `content_type == "application/pdf"`, `%PDF-` magic header bytes, non-empty size `<= 20 MB`.
  - If `owner_type == ASSET`, verifies asset exists for caller's `tenant_id` (`404` if missing/cross-tenant).
  - Uploads via `IFileStorageService.UploadAsync(...)` to `tenants/{tenantId}/{ownerType}/{documentId}.pdf` with SHA-256 digest.
  - Persists `DocumentAttachment` row via `IDocketingUnitOfWork`.
- `Queries/DownloadDocument/DownloadDocumentQuery.cs`
  - Allowed roles: any authenticated tenant role (`COMPANY_ADMIN`, `IP_MANAGER`, `FINANCE_APPROVER`, `PLATFORM_OPS`) with required `X-Tenant-Id` (`403` if missing).
  - Tenant-scoped lookup returns `404` when missing or cross-tenant (no existence leakage).
  - Calls `IFileStorageService.DownloadAsync(tenantId, attachment.BlobUri, ct)` verifying `tenants/{tenantId}/` prefix.
- `Queries/ListAssets/ListAssetsQuery.cs`
  - Requires `X-Tenant-Id` (`403` if missing); returns tenant-scoped `IpAssetDto[]` with nested `DocketEventDto[]` and `DocumentAttachmentDto[]`.

### Existing BuildingBlocks Update
- `backend/src/BuildingBlocks/IpPlatform.BuildingBlocks.Infrastructure/Persistence/AuditSaveChangesInterceptor.cs`
  - Updated `ResolveAction(EntityEntry entry, string entityType)` so `DocketEvent` transitioning `VerificationStatus` to `VERIFIED` records action `DOCKET_EVENT_VERIFIED`, and added friendly action names for `IP_ASSET_CREATED`, `DOCKET_EVENT_CREATED`, and `DOCUMENT_ATTACHED`.

---

## 3. Infrastructure & API

**New Project**: `backend/src/Modules/Docketing/IpPlatform.Modules.Docketing.Infrastructure/`
*(NuGet packages: `Azure.Identity`, `Azure.Storage.Blobs`, `Microsoft.EntityFrameworkCore.Design`, `Npgsql.EntityFrameworkCore.PostgreSQL`.)*

### Files
- `IpPlatform.Modules.Docketing.Infrastructure.csproj`
- `DocketingModuleExtensions.cs`
- `Persistence/DocketingDbContext.cs` (schema `docketing`, fail-closed `HasQueryFilter` on `IpAsset`, `DocketEvent`, `DocumentAttachment`, `OutboxMessage`)
- `Persistence/DocketingDbContextFactory.cs`
- `Persistence/DocketingUnitOfWork.cs`
- `Persistence/Configurations/DocketingConfigurations.cs`
- `Persistence/Repositories/DocketingRepositories.cs`
- `Persistence/Migrations/20261225191349_InitialDocketing.cs` (+ Designer & Snapshot)
- `Storage/BlobStorageOptions.cs` (section `AzureBlob`)
- `Storage/AzureBlobStorageService.cs` (Azurite via `ConnectionString` locally; `DefaultAzureCredential` via `AccountName`/`ServiceUri` in AKS)

### EF Core 11 Schema: `docketing`

| Table | Columns & Types | Constraints / Indexes |
|---|---|---|
| `docketing.ip_assets` | `id` (`uuid` PK), `tenant_id` (`uuid`), `asset_type` (`varchar(24)`), `jurisdiction_code` (`char(2)`), `title` (`varchar(250)`), `official_number` (`varchar(64)`), `filing_date` (`date` NULL), `grant_date` (`date`), `status` (`varchar(24)`), `created_at_utc` (`timestamptz`), `updated_at_utc` (`timestamptz`) | `ix_ip_assets_tenant_id`; `ux_ip_assets_tenant_jurisdiction_number` UNIQUE `(tenant_id, jurisdiction_code, official_number)`; `ck_ip_assets_filing_lte_grant` |
| `docketing.docket_events` | `id` (`uuid` PK), `tenant_id` (`uuid`), `asset_id` (`uuid` FK → `ip_assets.id` CASCADE), `event_type` (`varchar(40)`), `window_label` (`varchar(40)`), `window_open_date` (`date`), `raw_due_date` (`date`), `due_date` (`date`), `grace_end_date` (`date`), `rule_version` (`varchar(40)`), `verification_status` (`varchar(24)`), `verified_by_actor_id` (`varchar(120)` NULL), `verified_at_utc` (`timestamptz` NULL), `created_at_utc` (`timestamptz`) | `ix_docket_events_tenant_id`; `ix_docket_events_asset_id`; `ux_docket_events_tenant_asset_window` UNIQUE `(tenant_id, asset_id, window_label)`; `ck_docket_events_window_order` |
| `docketing.document_attachments` | `id` (`uuid` PK), `tenant_id` (`uuid`), `owner_type` (`varchar(24)`), `owner_id` (`uuid`), `file_name` (`varchar(255)`), `content_type` (`varchar(100)`), `file_size_bytes` (`bigint`), `blob_uri` (`varchar(1000)`), `sha256_hash` (`char(64)`), `uploaded_by_actor_id` (`varchar(120)`), `uploaded_at_utc` (`timestamptz`) | `ix_document_attachments_tenant_id`; `ix_document_attachments_owner` `(tenant_id, owner_type, owner_id)`; `ck_document_attachments_size_positive`; `ck_document_attachments_pdf` |
| `docketing.outbox_messages` | `id` (`uuid` PK), `tenant_id` (`uuid`), `event_type` (`varchar(200)`), `payload_json` (`jsonb`), `occurred_at_utc` (`timestamptz`), `processed_at_utc` (`timestamptz` NULL), `retry_count` (`int` DEFAULT 0), `error` (`text` NULL) | `ix_outbox_messages_tenant_id`; partial index `ix_outbox_messages_unprocessed` (`processed_at_utc IS NULL`) |

### REST Endpoints (`backend/src/Host.Api/Endpoints/DocketingEndpoints.cs`)

| Method & Route | Allowed Role(s) | Request / Response |
|---|---|---|
| `POST /api/v1/assets` | `IP_MANAGER` | JSON body → `201 Created` (`CreateAssetResultDto`) |
| `GET /api/v1/assets` | All Tenant Roles | → `200 OK` (`IpAssetDto[]`) |
| `POST /api/v1/documents` | `IP_MANAGER`, `PLATFORM_OPS` | `multipart/form-data` (`file`, `ownerType`, `ownerId`) → `201 Created` (`DocumentAttachmentDto`) |
| `GET /api/v1/documents/{id}/download` | All Tenant Roles | → `200 OK` (`application/pdf` stream, `nosniff`, `X-Document-Sha256`); `404` cross-tenant |
| `POST /api/v1/docket-events/{id}/verify` | `IP_MANAGER` | → `200 OK` (`VerifyDocketEventResultDto`); `403` wrong role; `404` cross-tenant; `409` already verified |

### Host.Api & Infra Parity
- `Program.cs`: register `AddDocketingModule`, MediatR & FluentValidation markers, `DocketingDbContext` startup migration, `MapDocketingEndpoints`, and `BlobStorageHealthCheck` (`blob_storage`, tag `ready`).
- `appsettings.json`: `AzureBlob` section configured for local Azurite (`UseDevelopmentStorage=true`, container `ip-documents`).
- `infra/helm/ip-platform/templates/api-deployment.yaml`: set `AzureBlob__CreateContainerIfNotExists: "false"` for least-privilege AKS Workload Identity.

---

## 4. Angular 22 UI

- `frontend/src/app/core/models/docketing.models.ts` — strict TypeScript DTO interfaces.
- `frontend/src/app/core/services/docketing-api.service.ts` — typed `HttpClient` service (`downloadDocument` uses `responseType: 'blob'`).
- `frontend/src/app/features/portfolio/portfolio.routes.ts` — lazy route for `/portfolio`.
- `frontend/src/app/features/portfolio/portfolio-page.component.ts` — Standalone Component with Signals & Signal Forms (`@angular/forms/signals`), Add Asset form with optional Grant PDF upload, asset/deadline table with weekend-rollover tooltip, PDF download button, and `IP_MANAGER`-only Verify Deadline button.
- `frontend/src/app/features/portfolio/portfolio-page.component.spec.ts` — Vitest component tests.
- `frontend/src/app/app.routes.ts` & `frontend/src/app/app.ts` — `/portfolio` route and primary navigation bar.

---

## 5. Verification & Exit Gate

### Confirmed Design Decisions
1. **Cross-tenant PDF download status code**: `404 Not Found` (avoids resource-existence leakage).
2. **EP Patent renewal anchor**: optional `filingDate`, falling back to `grantDate` if omitted (`EP-PAT-ANNUAL-V1`).
3. **Asset creation role**: restricted to `IP_MANAGER`.

### Gate Summary (Executed 2026-12-25)
| Gate | Status | Evidence |
|---|---|---|
| `01-planner` | **PASS** | Plan approved by user |
| `02-builder` | **PASS** | `dotnet build IpPlatform.slnx --no-incremental` (0 warnings, 0 errors); `npm run build` succeeded |
| `03-reviewer` | **APPROVE** | 0 Critical/High; 2 Medium fixed (`ExtractBlobName` unescape-before-check, `<input type="file">` reset); 2 Low non-blocking notes |
| `04-qa` | **PASS** | **66/66 passed** (`Docketing.UnitTests`: 12, `Tenancy.UnitTests`: 15, `ArchitectureTests`: 23, `IntegrationTests`: 10 incl. PostgreSQL+RabbitMQ+Azurite, Frontend Vitest: 6) |
| `05-deployer` | **READY** | `docker-compose: OK`, zero hardcoded secrets in Helm/TF, `README.md` updated (`terraform`/`helm` CLIs not installed on local host) |
