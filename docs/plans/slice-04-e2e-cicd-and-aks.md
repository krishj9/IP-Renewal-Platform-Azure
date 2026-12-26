# Vertical Slice Plan — Slice 4 (E2E Acceptance Hardening, CI/CD & Azure/AKS Readiness)

## Slice ID & BRD Mapping
- **Slice**: `Slice 4: Full E2E Acceptance Suite, Cloud Config Parity, Multi-AZ AKS Terraform, Helm/KEDA & CI/CD`
- **BRD IDs**: End-to-end acceptance hardening across **`BR-01`–`BR-09`** + all 5 Golden Business Rules + `.agents/skills/05-deployer/references/deployment-checklist.md`.
- **Bounded Contexts**: Cross-cutting composition hardening in `Host.Api`, full-stack E2E suite in `backend/tests/E2E/`, Terraform in `infra/terraform/`, Helm in `infra/helm/ip-platform/`, and GitHub Actions in `.github/workflows/ci-cd.yml`.
- **Status**: **PLANNED** (`01-planner` — awaiting user approval before `02-builder`).

---

## 1. Domain & Application Layer (Zero New Business Logic)
- No new Bounded Contexts or Phase 2 scope (`OCR`, `ML`, `LEDES`, `Elasticsearch` remain strictly excluded).
- Existing `Domain` and `Application` layers across `Tenancy`, `Docketing`, `Payments`, and `OpsAudit` remain untouched and protected by the 30 `NetArchTest` rules.

---

## 2. Host.Api Cloud Transport & Storage Parity

### Files
- `backend/src/Host.Api/IpPlatform.Host.Api.csproj`
  - Add `MassTransit.Azure.ServiceBus.Core` and `Azure.Identity` so `Host.Api` supports configuration-driven transport switching (`RabbitMq` locally ↔ `AzureServiceBus` on AKS with Workload Identity).
- `backend/src/Host.Api/Program.cs`
  - Read `Messaging:Transport` (default `"RabbitMq"`):
    - `"RabbitMq"` → `x.UsingRabbitMq(...)` (local Docker Compose & Testcontainers).
    - `"AzureServiceBus"` → `x.UsingAzureServiceBus((context, cfg) => { cfg.Host(new Uri($"sb://{namespaceFqdn}"), h => h.TokenCredential = new DefaultAzureCredential()); cfg.ConfigureEndpoints(context); })` (zero static SAS connection strings).
  - Register `MassTransitHealthCheck` as `"rabbitmq"` when `RabbitMq` and `"azure_service_bus"` when `AzureServiceBus`.
- `backend/src/Host.Api/appsettings.json` & `appsettings.Development.json`
  - Add `"Messaging": { "Transport": "RabbitMq" }` in `appsettings.json`.
  - Move `"AzureBlob": { "ConnectionString": "UseDevelopmentStorage=true", "CreateContainerIfNotExists": true }` to `appsettings.Development.json` and leave `ConnectionString: ""` in `appsettings.json` so AKS `AzureBlob__AccountName` is never shadowed by Azurite defaults.
- `backend/src/Host.Api/Dockerfile` & `frontend/Dockerfile`
  - Verify non-root runtime user compatibility (`USER 1654` / `nginx` unprivileged on port `8080`) matching AKS `securityContext.runAsNonRoot: true`.

---

## 3. Infrastructure: Azure / AKS Terraform & Helm / KEDA

### A. Terraform Module Layout (`infra/terraform/`)
Refactor the existing flat `infra/terraform/main.tf` into composable, auditable local modules while keeping root variables/outputs backward-compatible with `infra/scripts/deploy-azure.sh`:

```text
infra/terraform/
├── versions.tf                        # Terraform >= 1.9, azurerm ~> 4.14, remote azurerm backend
├── variables.tf                       # environment, location, AKS Multi-AZ, PG HA, tags
├── main.tf                            # Wires modules below with zero static secrets
├── outputs.tf                         # RG, AKS, ACR, KV, Workload Identity, ASB, Storage, PG FQDN
├── environments/
│   ├── staging.tfvars                 # 2-node staging defaults
│   └── prod.tfvars                    # Multi-AZ prod defaults (zones 1,2,3 + PG ZoneRedundant HA)
└── modules/
    ├── network/                       # VNet, snet-aks, snet-postgres (delegated), snet-private-endpoints, 4 Private DNS Zones + VNet links
    ├── aks/                           # Multi-AZ AKS (zones ["1","2","3"], Azure CNI Overlay + pod_cidr 10.244.0.0/16, Workload Identity OIDC, Key Vault CSI, KEDA, autoscaling), ACR (admin_enabled=false) + AcrPull role, User-Assigned Managed Identity + Federated Credential
    ├── postgres/                      # PostgreSQL Flexible Server 16 (Private VNet, optional ZoneRedundant HA, 14-day backup, TLS required) + ip_platform DB
    ├── servicebus/                    # Azure Service Bus Premium (local_auth_enabled=false, Private Endpoint, zone_redundant toggle), queues (renewals-dispatch, docket-event-verified, check-pto-status, renewal-confirmed) with DLQ (dead_lettering_on_message_expiration=true, max_delivery_count=5), topic (platform-events), RBAC Data Owner for Workload Identity
    ├── storage/                       # Storage Account (ZRS, shared_access_key_enabled=false, public_network_access_enabled=false, TLS 1.2, Private Endpoint), private container ip-documents, RBAC Storage Blob Data Contributor
    └── keyvault/                      # Azure Key Vault (RBAC-only, purge protection, Private Endpoint), Key Vault Secrets User for Workload Identity, ConnectionStrings--DefaultConnection secret
```

### B. Helm Chart, `values-aks.yaml` & KEDA (`infra/helm/ip-platform/`)
```text
infra/helm/ip-platform/
├── Chart.yaml
├── values.yaml                        # Baseline chart defaults
├── values-aks.yaml                    # AKS production/staging override switching RabbitMQ -> AzureServiceBus & Azurite -> Azure Blob Storage via Workload Identity
└── templates/
    ├── _helpers.tpl
    ├── serviceaccount.yaml            # Workload Identity client-id annotation
    ├── secretproviderclass.yaml       # Key Vault CSI -> K8s secret sync (DB connection string only)
    ├── api-deployment.yaml            # .NET 11 API + /health/live & /health/ready + resource limits + non-root securityContext + AzureBlob__ConnectionString="" + AzureBlob__CreateContainerIfNotExists="false"
    ├── web-deployment.yaml            # Angular 22 Nginx SPA + probes + resource limits + non-root securityContext
    ├── keda-scaledobject.yaml         # KEDA ScaledObject + TriggerAuthentication (Workload Identity) scaling API on Azure Service Bus `renewals-dispatch` queue depth
    ├── pdb.yaml                       # PodDisruptionBudget (minAvailable: 1) for API and Web
    └── ingress.yaml
```
- Update `infra/scripts/deploy-azure.sh` to validate and deploy with `-f infra/helm/ip-platform/values-aks.yaml`.

---

## 4. CI/CD Pipeline (`.github/workflows/ci-cd.yml`)

Triggers: `push` to `main`, `pull_request` to `main`, and `workflow_dispatch`.

| Job | Steps |
|---|---|
| **`backend-ci`** | Checkout → `actions/setup-dotnet` (.NET 11) → `dotnet restore` → `dotnet build --no-incremental` (0 warnings) → `dotnet test backend/IpPlatform.slnx --logger trx` (Unit + `NetArchTest` + Testcontainers Integration + E2E Acceptance) → upload test artifacts |
| **`frontend-ci`** | Checkout → `actions/setup-node` (Node 22, npm cache) → `npm ci` → `npm test -- --watch=false` → `npm run build -- --configuration production` |
| **`infra-validate`** | Checkout → `hashicorp/setup-terraform` → `terraform fmt -check -recursive` → `terraform init -backend=false` → `terraform validate` → `azure/setup-helm` → `helm lint infra/helm/ip-platform -f infra/helm/ip-platform/values-aks.yaml` → `helm template` dry-run → static secret scan (fail if hardcoded `AccountKey=`, `SharedAccessKey=`, or `password=` in Helm/TF) |
| **`container-build`** | Needs `backend-ci`, `frontend-ci`, `infra-validate` → `docker/setup-buildx-action` → build `backend/src/Host.Api/Dockerfile` & `frontend/Dockerfile` (`linux/amd64`) → optionally login via Azure OIDC & push to ACR on `main` when `ACR_LOGIN_SERVER` repo variable is configured |

---

## 5. Full End-to-End Acceptance Suite & Exit Gate

### New Project: `backend/tests/E2E/IpPlatform.E2E.Tests/`
*(Added to `backend/IpPlatform.slnx` under `/tests/E2E/`; uses Testcontainers PostgreSQL 16 + RabbitMQ 3 + Azurite + `atmoz/sftp`.)*

### Files
- `IpPlatform.E2E.Tests.csproj`
- `Fixtures/E2ETestFixture.cs` (isolated 4-container Testcontainers fixture + typed HTTP helper client)
- `AcmeRoboticsAcceptanceTests.cs`:
  1. **`AcmeRobotics_DayInTheLife_FullMvpHappyPath_AcrossAllThreeMockPtos`**
     - Onboards **Acme Robotics Inc.** (`SYSTEM`) → verifies `STANDARD` subscription + `$500.00` (`50,000` minor units) `SOFTWARE` invoice.
     - Adds **U.S. Patent** (`BULK_CSV`), **EP Patent** (`API_REST`), **JP Patent** (`LOCAL_AGENT`), and **US Trademark** (`TM-10YR`) as `IP_MANAGER`, uploading real **Grant PDFs** (`%PDF-1.4`) for each patent and verifying SHA-256 digests.
     - Verifies deadlines (`UNVERIFIED` → `VERIFIED`) → confirms Outbox/MassTransit auto-creates itemized `ESTIMATED` `RenewalOrder`s.
     - Instructs `PAY` on the 3 patents and `LAPSE` on the trademark (confirms Finance cannot approve `INSTRUCTED_LAPSE` → `409`).
     - Approves all 3 `PAY` orders as `FINANCE_APPROVER` and flushes the `BULK_CSV` batch to `atmoz/sftp`.
     - Verifies all 3 reach `CONFIRMED_PAID`, downloads all stored **Grant PDFs** and **Official Receipt PDFs** via `GET /api/v1/documents/{id}/download`.
     - Verifies automatic next-deadline rollover (`UNVERIFIED` next `EP-YR-XX` and `JP-ANN-XX` docket events created).
     - Verifies `GET /api/v1/invoices`: `1 SOFTWARE` (`$500`) + `3 RENEWAL` invoices strictly separating `PASS_THROUGH_PTO_FEE`, `PASS_THROUGH_AGENT_FEE`, and `PLATFORM_SERVICE_FEE`.
     - Verifies `ops.audit_entries` contains immutable audit records covering onboarding, asset creation, verification, instruction, approval, confirmation, and invoicing.
  2. **`SafetyGates_Timeout_PartialBatchFailure_And_FeeVariance`**
     - `Mock-API-PTO` `TIMEOUT`: holds order in `AWAITING_CONFIRMATION`, proves **zero double-pay** (1 transaction only after dwell), opens `PAYMENT_TIMEOUT` Ops ticket.
     - `Mock-Bulk-PTO` `PARTIAL_FAIL`: flushes 5 US patents to `atmoz/sftp` → **4 of 5** `CONFIRMED_PAID`, **1 of 5** isolated to `EXCEPTION` + Ops ticket → Ops `CONTROLLED_RETRY` completes attempt 2 (`{orderId}:2`).
     - `Mock-Agent-PTO` `FEE_VARIANCE`: +`$120` FX delta routes to Ops queue → Ops resolves via `APPROVE_FEE_VARIANCE` → `CONFIRMED_PAID` + `RENEWAL` invoice reflecting actual pass-through PTO fee.
  3. **`SecurityGate_CrossTenantIsolation_BlocksAssetsInvoicesRenewalsExceptionsAndPdfs`**
     - Onboards `Rival Corp` (`Tenant B`) → verifies `Tenant B` gets empty lists for `Tenant A`'s assets, renewals, invoices, and Ops exceptions, and receives `404 Not Found` attempting to verify `Tenant A`'s docket event, instruct/approve `Tenant A`'s renewal, or download `Tenant A`'s Grant PDF or Receipt PDF.

### Verification Commands (for `04-qa` & `05-deployer`)
- `cd backend && dotnet test IpPlatform.slnx --verbosity normal` (Unit + `NetArchTest` + Integration + E2E)
- `cd frontend && npm test -- --watch=false && npm run build -- --configuration production`
- Docker image smoke builds: `docker build -f backend/src/Host.Api/Dockerfile backend` and `docker build -f frontend/Dockerfile frontend`
- `docker compose -f infra/docker-compose.yml config --quiet` + static secret scan across `infra/` and `.github/`
- Update `README.md` with Slice 4 E2E test instructions, AKS deployment (`values-aks.yaml` + Terraform modules), and CI/CD workflow overview.

---

### Assumptions to Confirm Before `02-builder`
1. **E2E project location**: Placing the E2E suite at `backend/tests/E2E/IpPlatform.E2E.Tests/` and adding it to `backend/IpPlatform.slnx` so a single `dotnet test backend/IpPlatform.slnx` runs Unit + `NetArchTest` + Integration + E2E cleanly (in CI and locally).
2. **Terraform modularization**: Refactoring `infra/terraform/` into 6 clean local modules (`network`, `aks`, `postgres`, `servicebus`, `storage`, `keyvault`) while preserving all existing root variable and output names so `infra/scripts/deploy-azure.sh` continues working seamlessly.
3. **Host CLI note**: Since `terraform` and `helm` CLIs are not installed on this local macOS host, `05-deployer` will run Docker image builds (`Host.Api` & `frontend`), Docker Compose config validation, YAML/HCL/secret checks, and the full CI/CD workflow will execute `terraform fmt -check`, `terraform validate`, `helm lint`, and `helm template` in GitHub Actions (or locally if you'd like them installed via Homebrew first).
