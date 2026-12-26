# 03 — Azure / AKS Deployment Runbook

Production and staging deployment guide covering the actual Terraform (`infra/terraform/`), Helm chart (`infra/helm/ip-platform/`), KEDA autoscaling, Workload Identity + Private Link topology, deployment script (`infra/scripts/deploy-azure.sh`), and GitHub Actions OIDC pipeline (`.github/workflows/ci-cd.yml`).

---

## 1. Azure Cloud Topology (Private Link + Zero Static Secrets)

```mermaid
flowchart TB
    subgraph GH["GitHub Actions (.github/workflows/ci-cd.yml)"]
        OIDC["Azure OIDC Login (azure/login@v2)"]
    end

    subgraph VNet["Azure VNet 10.40.0.0/16 (vnet-ipplat-env)"]
        subgraph AksSubnet["snet-aks (10.40.0.0/20)"]
            AKS["AKS Cluster (OIDC + Workload Identity + Key Vault CSI + KEDA)"]
            API["Pod: ip-platform-api (.NET 11, non-root UID 1654)"]
            WEB["Pod: ip-platform-web (Angular 22 + Nginx :8080)"]
            KEDA["KEDA ScaledObject (queue: renewals-dispatch)"]
        end

        subgraph PgSubnet["snet-postgres (10.40.16.0/24 — Delegated)"]
            PG[("PostgreSQL Flexible Server 16 (public_network_access_enabled = false)")]
        end

        subgraph PeSubnet["snet-private-endpoints (10.40.17.0/24)"]
            PESB["pe-sb: Azure Service Bus Premium (local_auth_enabled = false)"]
            PEBLOB["pe-blob: Storage Account ZRS (shared_access_key_enabled = false)"]
            PEKV["pe-kv: Azure Key Vault (rbac_authorization_enabled = true)"]
        end
    end

    ACR["Azure Container Registry (admin_enabled = false)"]
    MI["User-Assigned Managed Identity (id-ipplat-env-workload)"]

    OIDC -->|"Terraform + Docker Push + Helm"| ACR
    OIDC --> AKS
    AKS -->|"AcrPull (kubelet identity)"| ACR
    API -.->|"Federated OIDC Token"| MI
    KEDA -.->|"TriggerAuthentication"| MI
    MI -->|"Azure Service Bus Data Owner"| PESB
    MI -->|"Storage Blob Data Contributor"| PEBLOB
    MI -->|"Key Vault Secrets User"| PEKV
    API -->|"SSL Mode=Require"| PG
```

---

## 2. Terraform Infrastructure Reference (`infra/terraform/`)

All Azure resources are declared in `infra/terraform/main.tf` (`Terraform >= 1.9.0`, `hashicorp/azurerm ~> 4.14`, remote `azurerm` state backend):

| Terraform Resource | File | Key Security & Parity Settings |
| :--- | :--- | :--- |
| `azurerm_virtual_network.main` + `azurerm_subnet.{aks,postgres,private_endpoints}` | `main.tf` | `10.40.0.0/16` VNet isolating AKS nodes, delegated PostgreSQL subnet, and Private Endpoints |
| `azurerm_private_dns_zone.zones` + `links` | `main.tf` | Links `privatelink.postgres.database.azure.com`, `privatelink.servicebus.windows.net`, `privatelink.vaultcore.azure.net`, `privatelink.blob.core.windows.net` |
| `azurerm_container_registry.main` | `main.tf` | `Standard` SKU, `admin_enabled = false`; `AcrPull` granted to AKS `kubelet_identity` |
| `azurerm_kubernetes_cluster.main` | `main.tf` | `oidc_issuer_enabled = true`, `workload_identity_enabled = true`, `key_vault_secrets_provider` (rotation enabled), `workload_autoscaler_profile { keda_enabled = true }` |
| `azurerm_user_assigned_identity.workload` + `azurerm_federated_identity_credential.workload` | `main.tf` | Trusts `system:serviceaccount:${var.k8s_namespace}:${var.k8s_service_account_name}` (`ip-platform` / `ip-platform-api`) |
| `azurerm_postgresql_flexible_server.main` + `database.app` | `main.tf` | PostgreSQL `16`, VNet-injected (`public_network_access_enabled = false`), 14-day backups, database `ip_platform` |
| `azurerm_servicebus_namespace.main` + `queue.renewals_dispatch` + `private_endpoint.servicebus` | `main.tf` | `Premium` SKU, `public_network_access_enabled = false`, `local_auth_enabled = false`, queue `renewals-dispatch` (`dead_lettering_on_message_expiration = true`, `max_delivery_count = 5`) |
| `azurerm_storage_account.documents` + `container.documents` + `private_endpoint.blob` | `main.tf` | `ZRS`, `public_network_access_enabled = false`, `shared_access_key_enabled = false`, `min_tls_version = TLS1_2`, private container `ip-documents` |
| `azurerm_key_vault.main` + `secret.db_connection_string` + `private_endpoint.keyvault` | `main.tf` | RBAC-only, purge protection enabled, `public_network_access_enabled = false`; stores `ConnectionStrings--DefaultConnection` |

### Environment Variables (`infra/terraform/variables.tf` & `environments/staging.tfvars`)

`infra/terraform/environments/staging.tfvars` configures:
- `project_name = "ipplat"`, `environment = "staging"`, `location = "eastus2"`
- `aks_node_count = 2`, `aks_vm_size = "Standard_D4s_v5"`
- `postgres_sku_name = "GP_Standard_D2s_v3"`, `k8s_namespace = "ip-platform"`

---

## 3. Helm Chart & KEDA Reference (`infra/helm/ip-platform/`)

| Manifest | Purpose |
| :--- | :--- |
| `Chart.yaml` & `values.yaml` | Defines image repos, resource requests/limits, `messaging.transport: AzureServiceBus`, `messaging.renewalsQueueName: renewals-dispatch`, Key Vault CSI, and KEDA thresholds |
| `templates/serviceaccount.yaml` | Creates `ip-platform-api` ServiceAccount with `azure.workload.identity/client-id` annotation |
| `templates/secretproviderclass.yaml` | Mounts `ConnectionStrings--DefaultConnection` (and, in production, `PaymentWebhooks--Secrets--card` / `PaymentWebhooks--Secrets--ach` HMAC signing keys for Slice 5 and PGP bank-exchange private/public keys for Slices 6–8) from Azure Key Vault via CSI driver and syncs K8s Secret `ip-platform-secrets` |
| `templates/api-deployment.yaml` | Runs `.NET 11` container as non-root (`uid: 1654`), drops all Linux capabilities, injects `AzureBlob__AccountName`, `AzureBlob__ContainerName` (`ip-documents`), `AzureBlob__CreateContainerIfNotExists="false"`, `Messaging__Transport`, `AzureServiceBus__Namespace`, and probes `/health/live` & `/health/ready` on `:8080` |
| `templates/web-deployment.yaml` | Runs `Angular 22` Nginx container on `:8080` with `/` liveness & readiness probes |
| `templates/keda-scaledobject.yaml` | Configures `TriggerAuthentication` (`podIdentity.provider: azure-workload`) + `ScaledObject` scaling `ip-platform-api` from `minReplicaCount: 2` to `maxReplicaCount: 10` when `renewals-dispatch` queue exceeds `10` messages |
| `templates/ingress.yaml` | Optional TLS Ingress routing `/api` → `ip-platform-api` and `/` → `ip-platform-web` |

> [!NOTE]
> **Transport & Storage Parity Detail:** `AzureBlobStorageService` (`DocketingModuleExtensions.cs`) already switches automatically between `AzureBlob:ConnectionString` (local Azurite) and `AzureBlob:AccountName` + `DefaultAzureCredential` (AKS Workload Identity). For `MassTransit`, `Program.cs` currently wires `UsingRabbitMq(...)` for local/Testcontainers execution while `values.yaml` and `api-deployment.yaml` pass `Messaging__Transport=AzureServiceBus` and `AzureServiceBus__Namespace` (switching `Program.cs` to branch on `Messaging:Transport` is planned in `docs/plans/slice-04-e2e-cicd-and-aks.md`).

---

## 4. Automated Deployment via `infra/scripts/deploy-azure.sh`

### Prerequisites on Operator Machine
- `az` (authenticated via `az login`), `terraform` (`>= 1.9.0`), `helm` (`>= 3.16`), `kubectl`, and `docker` (with `buildx`).

### Step 1: Dry-Run Infrastructure Plan (`--plan-only`)

Use `--bootstrap-state` on first run to create the remote Terraform state Resource Group, Storage Account, and `tfstate` blob container:

```bash
./infra/scripts/deploy-azure.sh \
  --env staging \
  --location eastus2 \
  --state-rg rg-ipplat-tfstate \
  --state-sa stipplattfstate01 \
  --bootstrap-state \
  --plan-only
```

### Step 2: Full Provision, Image Push & Helm Rollout

```bash
./infra/scripts/deploy-azure.sh \
  --env staging \
  --location eastus2 \
  --state-rg rg-ipplat-tfstate \
  --state-sa stipplattfstate01
```

What `deploy-azure.sh` executes end-to-end:
1. Runs `terraform fmt -check -recursive`, `terraform init`, `terraform validate`, `terraform plan`, and `terraform apply`.
2. Reads Terraform outputs (`acr_login_server`, `aks_cluster_name`, `key_vault_name`, `workload_identity_client_id`, `service_bus_namespace`, `storage_account_name`).
3. Builds `linux/amd64` images from `backend/src/Host.Api/Dockerfile` and `frontend/Dockerfile` and pushes them to ACR.
4. Fetches AKS credentials (`az aks get-credentials`), runs `helm lint`, and executes `helm upgrade --install --atomic --wait`.
5. Verifies `kubectl rollout status` for both `deployment/ip-platform-api` and `deployment/ip-platform-web`.

---

## 5. CI/CD Pipeline Reference (`.github/workflows/ci-cd.yml`)

The GitHub Actions workflow runs on every `push` and `pull_request` to `main` (plus manual `workflow_dispatch`):

1. **`backend-ci`**: `.NET 11` Release build + `dotnet test IpPlatform.slnx` (`128` backend tests: `62` Unit + `44` `NetArchTest` incl. PCI raw-PAN & BouncyCastle/KeyVault isolation rules + `22` 4-container Testcontainers Integration across `29` tables).
2. **`frontend-ci`**: Node 22 `npm ci`, production `npm run build`, and headless Vitest (`npm test -- --watch=false`).
3. **`infra-validate`**: `docker compose config --quiet`, `bash -n infra/scripts/deploy-azure.sh`, Terraform `1.9.8` `fmt -check` & `validate`, and Helm `v3.16.3` `lint` & `template`.
4. **`deploy-azure`** *(gated on `vars.AZURE_DEPLOY_ENABLED == 'true'` or `workflow_dispatch` with `run_deploy: true`)*: Authenticates via **GitHub OIDC federated credentials** (`secrets.AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` — zero client secrets), applies Terraform, builds/pushes images to ACR, and rolls out the Helm chart to AKS.

---

## 6. Post-Deployment Smoke Checks & Troubleshooting

```bash
# 1. Check pod health and Workload Identity env injection
kubectl -n ip-platform get pods -o wide
kubectl -n ip-platform describe pod -l app.kubernetes.io/component=api | grep -A6 "AZURE_"

# 2. Port-forward API and verify readiness checks
kubectl -n ip-platform port-forward svc/ip-platform-api 8080:8080 &
curl -s http://localhost:8080/health/live
curl -s http://localhost:8080/health/ready

# 3. Inspect KEDA ScaledObject & HPA status
kubectl -n ip-platform get scaledobject,hpa

# 4. Run database migrations as a one-off job or controlled rollout if applyMigrationsOnStartup=false
helm upgrade --install ip-platform infra/helm/ip-platform \
  --namespace ip-platform \
  --reuse-values \
  --set api.applyMigrationsOnStartup=true
```

---

## 7. Related Architecture Documents

- [As-Built Core System LLD (`Slices 0–3 & 5–8`)](../architecture/LLD-core-system.md)
- [Payment Rails & Bank Reconciliation Specification (`Slices 5–8`, incl. Key Vault PGP keys for Slices 6–8)](../architecture/SPEC-payment-rails-and-reconciliation.md)
- [Slice 4 Plan — E2E Hardening, `AzureServiceBus` Switch & Modular Terraform](../plans/slice-04-e2e-cicd-and-aks.md)
