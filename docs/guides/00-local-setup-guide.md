# 00 — Local Setup Guide (Docker Compose, Minikube & Docker Desktop Kubernetes)

Step-by-step instructions for running the **IP & Trademark Renewal Platform** locally using any of three modes:

1. **Docker Compose (Hybrid Local Dev)** — Runs the 4 backing services (`PostgreSQL 16`, `RabbitMQ 3`, `Azurite`, `Mock SFTP`) in Docker while you run the `.NET 11` API and `Angular 22` SPA directly on your host with hot reload and the `DEV MODE` role switcher.
2. **Local Kubernetes with Minikube** — Builds container images for both the `.NET 11` API and `Angular 22` + Nginx SPA and deploys the entire 6-service stack into a local Minikube cluster (`ip-platform-local` namespace) with zero Azure account required.
3. **Docker Desktop Built-in Kubernetes** — Deploys the exact same [`infra/k8s/local-minikube.yaml`](../../infra/k8s/local-minikube.yaml) manifest directly to Docker Desktop's built-in Kubernetes cluster (`docker-desktop` context) without installing Minikube.

---

## Choosing a Local Setup Mode

| Feature | Option 1: Docker Compose (`infra/docker-compose.yml`) | Option 2: Minikube (`infra/k8s/local-minikube.yaml`) | Option 3: Docker Desktop Kubernetes (`infra/k8s/local-minikube.yaml`) |
| :--- | :--- | :--- | :--- |
| **Best for** | Day-to-day coding, debugging, live UI walkthroughs, running tests | Testing full container builds & K8s in a separate Minikube VM/container | Testing full container builds & K8s using Docker Desktop's built-in cluster |
| **Backing services** | 4 containers via Docker Compose (`postgres`, `rabbitmq`, `azurite`, `sftp`) | 4 Deployments + Services inside Minikube (`ip-platform-local`) | 4 Deployments + Services inside `docker-desktop` (`ip-platform-local`) |
| **API & Web runtime** | Host processes (`dotnet run` on `:5080`, `npm start` on `:4200`) | Containerized pods (`ip-platform-api:local` + `ip-platform-web:local` on `:8080`) | Containerized pods (`ip-platform-api:local` + `ip-platform-web:local` on `:8080`) |
| **Browser URL** | [http://localhost:4200](http://localhost:4200) (CORS → `:5080`) | [http://localhost:8080](http://localhost:8080) (Nginx proxies `/api/` and `/health/` → `ip-platform-api:8080`) | [http://localhost:8080](http://localhost:8080) (Nginx proxies `/api/` and `/health/` → `ip-platform-api:8080`) |
| **`DEV MODE` Role Switcher** | **Visible** (`environment.development.ts`, `devMode: true`) | **Hidden** (`frontend/Dockerfile` uses `production` config, `devMode: false`) | **Hidden** (`frontend/Dockerfile` uses `production` config, `devMode: false`) |
| **Data persistence** | Named Docker volumes (`pg_data`, `azurite_data`, `sftp_data`) | Ephemeral container storage (resets when pods or namespace are recreated) | Ephemeral container storage (resets when pods or namespace are recreated) |
| **Azure account needed?** | No | No (uses `infra/k8s/local-minikube.yaml`, not the AKS Helm chart) | No (uses `infra/k8s/local-minikube.yaml`, not the AKS Helm chart) |

```mermaid
flowchart TB
    subgraph Opt1["Option 1: Docker Compose (Hybrid Dev)"]
        B1["Browser (:4200)"] --> NG["Angular 22 Dev Server (host :4200)"]
        NG -->|"HTTP + X-Tenant-Id / X-Role"| API1[".NET 11 Host.Api (host :5080)"]
        API1 --> DC["Docker Compose: Postgres :5432 | RabbitMQ :5672/:15672 | Azurite :10000 | SFTP :2222"]
    end

    subgraph Opt2["Option 2: Minikube (namespace: ip-platform-local)"]
        B2["Browser / curl (:8080)"] -->|"kubectl port-forward"| WEB2["ip-platform-web Pod (Nginx :8080)"]
        WEB2 -->|"/api/* & /health/*"| API2["ip-platform-api Pod (.NET 11 :8080)"]
        API2 --> K8S["In-Cluster Services: postgres:5432 | rabbitmq:5672 | azurite:10000 | sftp:2222"]
    end
```

---

## Prerequisites

Install the tools needed for your chosen setup path:

| Tool | Required Version | Needed For | Verification Command |
| :--- | :--- | :---: | :--- |
| **Git** | Any recent | Both | `git --version` |
| **Docker & Docker Compose v2** | Docker Engine `24+` (Docker Desktop, OrbStack, or Colima) | Both | `docker --version && docker compose version` |
| **.NET SDK** | `11.0.x` (`net11.0`) | Docker Compose & local tests | `dotnet --version` |
| **Node.js & npm** | Node `22+` / npm `11+` | Docker Compose & frontend tests | `node --version && npm --version` |
| **Minikube** | Latest stable | Minikube only | `minikube version` |
| **kubectl** | Latest stable | Minikube only | `kubectl version --client` |

### Quick Install Hints

- **macOS (Homebrew):**
  ```bash
  brew install --cask docker
  brew install minikube kubectl node@22
  # Install .NET 11 SDK from https://dotnet.microsoft.com/download
  ```
- **Windows (winget):**
  ```powershell
  winget install Docker.DockerDesktop Kubernetes.minikube Kubernetes.kubectl OpenJS.NodeJS.LTS Microsoft.DotNet.SDK.11
  ```
- **Linux:** Install [Docker Engine + Compose plugin](https://docs.docker.com/engine/install/), [.NET 11 SDK](https://dotnet.microsoft.com/download), [Node.js 22+](https://nodejs.org/), [kubectl](https://kubernetes.io/docs/tasks/tools/), and [Minikube](https://minikube.sigs.k8s.io/docs/start/).

### Verify Prerequisites & Clone the Repository

```bash
git clone https://github.com/krishj9/IP-Renewal-Platform-Azure.git
cd IP-Renewal-Platform-Azure

# Confirm Docker daemon is running
docker info --format '{{.ServerVersion}}'
```

> [!TIP]
> **Resource Recommendation:** Allocate at least **4 CPUs and 6 GB RAM** to Docker Desktop (or OrbStack/Colima) before running Minikube or the 4-container Testcontainers suite.

---

## Option 1: Running Locally with Docker Compose

In this mode, Docker Compose runs the 4 infrastructure dependencies (`infra/docker-compose.yml`), and you run the `.NET 11` API and `Angular 22` SPA locally for fast iteration and interactive role switching.

### Step 1.1: (Optional) Configure Port or Credential Overrides

Default credentials and ports work out of the box and match `backend/src/Host.Api/appsettings.json`. If another local service already uses a default port (for example, another PostgreSQL container on `5432`), copy `infra/.env.example` to `infra/.env` and adjust the conflicting port:

```bash
cp infra/.env.example infra/.env
```

> [!NOTE]
> If you change `POSTGRES_PORT`, `RABBITMQ_PORT`, `AZURITE_BLOB_PORT`, or `SFTP_PORT` in `infra/.env`, pass the matching environment variable overrides when starting the `.NET 11` API in Step 1.3 (see [Configuration & Environment Variables Reference](#configuration--environment-variables-reference)).

### Step 1.2: Start Backing Services

From the repository root:

```bash
docker compose -f infra/docker-compose.yml up -d
docker compose -f infra/docker-compose.yml ps
```

Wait until `ip-platform-postgres`, `ip-platform-rabbitmq`, and `ip-platform-azurite` report `healthy` (and `ip-platform-sftp` is `Up`):

| Service | Container | Image | Host Port(s) | Default Credentials | Purpose |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **PostgreSQL 16** | `ip-platform-postgres` | `postgres:16-alpine` | `5432` | DB `ip_platform` · `ip_user` / `ip_local_dev_password` | 4 isolated module schemas (`ops`, `tenancy`, `docketing`, `payments`; 29 tables) |
| **RabbitMQ 3** | `ip-platform-rabbitmq` | `rabbitmq:3-management-alpine` | `5672` (AMQP), `15672` (UI) | `guest` / `guest` | MassTransit broker (`renewals-dispatch` and integration event queues) |
| **Azurite** | `ip-platform-azurite` | `mcr.microsoft.com/azure-storage/azurite:latest` | `10000` (Blob), `10001`, `10002` | `UseDevelopmentStorage=true` | Local Azure Blob Storage emulator (container `ip-documents`) |
| **Mock SFTP** | `ip-platform-sftp` | `atmoz/sftp:latest` | `2222` | `pto_bulk` / `pto_local_pass` (`/upload`) | USPTO Bulk CSV, PGP NACHA/Virtual Card batches, Positive Pay, and BAI2 files |
| **Mock Bank Gateway** | `ip-platform-mock-bank` | `services/mock-bank-gateway/Dockerfile` | `8090` | `X-Mock-Behavior` / `/mock-gw/admin/*` | Standalone `.NET 11` Card/ACH REST Gateway, SFTP NACHA/VCard processor, Positive Pay & BAI2 generator (`mock_bank` schema) |

### Step 1.3: Start the `.NET 11` Modular Monolith API

Open a terminal in `backend/` and run the API in `Development` mode on port `5080`:

**macOS / Linux (bash or zsh):**
```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080
```

**Windows (PowerShell):**
```powershell
cd backend
$env:ASPNETCORE_ENVIRONMENT="Development"
dotnet run --project src/Host.Api --urls http://localhost:5080
```

> [!IMPORTANT]
> **Why both flags matter:** `backend/src/Host.Api` intentionally omits `Properties/launchSettings.json`. Setting `ASPNETCORE_ENVIRONMENT=Development` loads `appsettings.Development.json` (`Database:ApplyMigrationsOnStartup: true`), which automatically runs all 4 EF Core 11 DbContext migrations (`ops`, `tenancy`, `docketing`, `payments`) on boot. Passing `--urls http://localhost:5080` aligns the API with `frontend/src/environments/environment.development.ts`.

*(Optional — custom PostgreSQL port example if `5432` is occupied and `infra/.env` sets `POSTGRES_PORT=5433`)*:
```bash
cd backend
ASPNETCORE_ENVIRONMENT=Development \
ConnectionStrings__DefaultConnection="Host=localhost;Port=5433;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password" \
dotnet run --project src/Host.Api --urls http://localhost:5080
```

#### Applying EF Core 11 Migrations Manually (Optional)

If you modify EF Core entities or want to run migrations explicitly without auto-migration, use the repo-pinned `dotnet-ef` local tool (`backend/dotnet-tools.json`):

```bash
cd backend
dotnet tool restore
dotnet tool run dotnet-ef database update \
  --project src/Modules/Payments/IpPlatform.Modules.Payments.Infrastructure \
  --startup-project src/Host.Api \
  --context PaymentsDbContext
```

### Step 1.4: Verify API Readiness

In a new terminal, check the liveness and readiness endpoints:

```bash
curl -s http://localhost:5080/health/live
echo ""
curl -s http://localhost:5080/health/ready
```

Expected `/health/ready` output:

```json
{
  "status": "Healthy",
  "checks": {
    "postgres": { "status": "Healthy", "description": "PostgreSQL is reachable." },
    "rabbitmq": { "status": "Healthy", "description": "Message broker is ready." },
    "blob_storage": { "status": "Healthy", "description": "Blob storage is reachable." }
  }
}
```

### Step 1.5: Start the `Angular 22` Frontend

In a second terminal from the repository root:

```bash
cd frontend
npm install
npm start
```

Open **[http://localhost:4200](http://localhost:4200)** in your browser.

- The top **`DEV MODE` Role Switcher** banner injects `X-Role`, `X-Actor-Id`, and `X-Tenant-Id` into every `/api/v1/*` request via `tenantContextInterceptor` (stored in browser `localStorage` under `ip_platform_dev_session`).
- RabbitMQ Management UI is available at **[http://localhost:15672](http://localhost:15672)** (`guest` / `guest`).

### Step 1.6: Quick API Smoke Test (Docker Compose)

Verify tenant onboarding, subscription creation, and database writes end-to-end:

```bash
curl -s -X POST http://localhost:5080/api/v1/tenants \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: system-local" \
  -H "X-Role: SYSTEM" \
  -d '{
    "legalName": "Acme Robotics Inc.",
    "adminFullName": "Ada Lovelace",
    "billingEmail": "billing@acmerobotics.local",
    "countryCode": "US",
    "paymentMethodBrand": "VISA",
    "paymentMethodLast4": "4242",
    "paymentMethodToken": "tok_mock_local"
  }'
```

A `201 Created` response returns a minted `tenantId`, active `$500.00/mo` Standard Plan subscription, and initial `SOFTWARE` invoice.

### Step 1.7: Stop or Reset Docker Compose

Stop `dotnet run` and `npm start` with `Ctrl+C`, then stop the Docker services:

```bash
# Stop containers while preserving database, blob, and SFTP volumes
docker compose -f infra/docker-compose.yml down

# Stop containers AND wipe pg_data, azurite_data, and sftp_data for a clean slate
docker compose -f infra/docker-compose.yml down -v
```

---

## Option 2: Running Locally in Kubernetes (Minikube)

Use this path to run the entire 6-component stack (`postgres`, `rabbitmq`, `azurite`, `sftp`, `ip-platform-api`, `ip-platform-web`) inside a local single-node Kubernetes cluster.

> [!NOTE]
> **Why `infra/k8s/local-minikube.yaml` instead of `infra/helm/ip-platform/`?**
> The Helm chart under `infra/helm/ip-platform/` targets **Azure / AKS** (Workload Identity, Key Vault CSI Driver, Azure Service Bus Premium, Azure Blob Storage, and KEDA). For Minikube, `infra/k8s/local-minikube.yaml` provides a self-contained local cluster manifest that uses the exact same internal Service name (`ip-platform-api:8080`) expected by `frontend/nginx.conf`.

### Step 2.1: Start Minikube

Start a cluster with sufficient CPU and memory for all 6 pods:

```bash
minikube start --driver=docker --cpus=4 --memory=6144
kubectl config current-context
kubectl get nodes
```

Confirm `kubectl config current-context` prints `minikube` and the `minikube` node status is `Ready`.

### Step 2.2: Build Container Images for Minikube

`infra/k8s/local-minikube.yaml` references `ip-platform-api:local` and `ip-platform-web:local` with `imagePullPolicy: Never`, so both images must exist inside Minikube's container runtime.

#### Method A (Recommended): Build Inside Minikube's Docker Daemon

Point your current shell's Docker CLI at Minikube's internal daemon, then build both images from the **repository root**:

**macOS / Linux (bash or zsh):**
```bash
eval $(minikube -p minikube docker-env)
```

**Windows (PowerShell):**
```powershell
& minikube -p minikube docker-env --shell powershell | Invoke-Expression
```

Build both images (ensure you are at the repository root so build contexts `backend` and `frontend` resolve properly):

```bash
# Build .NET 11 Modular Monolith API
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend

# Build Angular 22 + Nginx SPA
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Build Standalone Mock Payment Gateway & Bank Simulator
docker build -f services/mock-bank-gateway/Dockerfile -t mock-bank-gateway:local services/mock-bank-gateway

# Confirm all images are available inside Minikube
docker images | grep -E "ip-platform|mock-bank-gateway"
```

> [!TIP]
> Both `backend/.dockerignore` and `frontend/.dockerignore` exclude local `bin/`, `obj/`, `node_modules/`, and `dist/` artifacts so host-OS binaries (such as macOS `darwin-arm64` native npm modules) are never copied over the Linux container build.

#### Method B (Alternative): Build on Host Docker & Load into Minikube

If you prefer not to modify your shell's Docker environment:

```bash
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

minikube image load ip-platform-api:local
minikube image load ip-platform-web:local
```

### Step 2.3: Deploy to Namespace `ip-platform-local`

Apply the self-contained Minikube manifest:

```bash
kubectl apply -f infra/k8s/local-minikube.yaml
```

Watch the pods initialize:

```bash
kubectl -n ip-platform-local get pods -w
```

Or wait programmatically for all 6 deployments to report ready:

```bash
kubectl -n ip-platform-local rollout status deployment/postgres --timeout=2m
kubectl -n ip-platform-local rollout status deployment/rabbitmq --timeout=2m
kubectl -n ip-platform-local rollout status deployment/azurite --timeout=2m
kubectl -n ip-platform-local rollout status deployment/sftp --timeout=2m
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

> [!NOTE]
> **Initial `ip-platform-api` restart is normal:** Because all deployments start concurrently and `ip-platform-api` runs EF Core 11 migrations on boot (`Database__ApplyMigrationsOnStartup=true`), `ip-platform-api` may briefly restart once (`RESTARTS: 1`) if it boots before `postgres` finishes accepting TCP connections. Once `postgres`, `rabbitmq`, and `azurite` are ready, `ip-platform-api` settles into `1/1 Running`.

### Step 2.4: Access the Application & Cluster Services

#### Option A: `kubectl port-forward` (Recommended on macOS & Docker Driver)

Forward the Nginx SPA service (which also proxies `/api/` and `/health/` to `ip-platform-api:8080`):

```bash
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

Open **[http://localhost:8080](http://localhost:8080)** in your browser.

Optional additional port-forwards (in separate terminals):

```bash
# RabbitMQ Management UI -> http://localhost:15672 (guest / guest)
kubectl -n ip-platform-local port-forward svc/rabbitmq 15672:15672

# Direct .NET 11 API access (bypassing Nginx) -> http://localhost:5080
kubectl -n ip-platform-local port-forward svc/ip-platform-api 5080:8080
```

#### Option B: `minikube service`

```bash
minikube service ip-platform-web -n ip-platform-local --url
```

> [!IMPORTANT]
> **Production Angular Build Behavior in Minikube:** `frontend/Dockerfile` runs `npm run build` with Angular's default `production` configuration (`frontend/src/environments/environment.ts`), which sets `apiBaseUrl: ''` (routing through Nginx `/api/`) and `devMode: false` (hiding the top `DEV MODE` role-switcher banner).
> - Use `curl` against `http://localhost:8080/api/v1/*` with `X-Actor-Id`, `X-Role`, and `X-Tenant-Id` headers to exercise all roles (see [02 — API & Domain Cookbook](02-api-and-domain-cookbook.md)).
> - In the browser, `SessionContextService` still reads `localStorage.getItem('ip_platform_dev_session')` (defaulting to `SYSTEM`), so `/onboarding` works out of the box and you can switch personas via Browser DevTools (`localStorage.setItem('ip_platform_dev_session', JSON.stringify({ tenantId: '<UUID>', actorId: 'ip-manager', role: 'IP_MANAGER' }))` followed by reload) or use Option 1 for full interactive UI switching.

### Step 2.5: Verify Health & Run a Smoke Test in Minikube

With `kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080` running in one terminal, run these checks in a second terminal:

```bash
# 1. Verify liveness & readiness through Nginx -> ip-platform-api:8080
curl -s http://localhost:8080/health/live
echo ""
curl -s http://localhost:8080/health/ready

# 2. Onboard a sample tenant
curl -s -X POST http://localhost:8080/api/v1/tenants \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: system-minikube" \
  -H "X-Role: SYSTEM" \
  -d '{
    "legalName": "Minikube Robotics Inc.",
    "adminFullName": "Ada Lovelace",
    "billingEmail": "billing@minikuberobotics.local",
    "countryCode": "US",
    "paymentMethodBrand": "VISA",
    "paymentMethodLast4": "4242",
    "paymentMethodToken": "tok_mock_minikube"
  }'

# 3. Verify Slice 5 mock payment rail modes
curl -s http://localhost:8080/api/v1/mocks/rails/modes \
  -H "X-Actor-Id: ops-minikube" \
  -H "X-Role: PLATFORM_OPS"
```

### Step 2.6: Inspect Cluster Logs, PostgreSQL, and SFTP

```bash
# Stream .NET 11 API and OutboxRelayWorker logs
kubectl -n ip-platform-local logs -f deployment/ip-platform-api

# Inspect PostgreSQL schemas and all 18 payments tables (Slices 3 & 5-8)
kubectl -n ip-platform-local exec -it deployment/postgres -- \
  psql -U ip_user -d ip_platform -c '\dn' -c '\dt payments.*'

# Inspect Mock SFTP outbound/inbound batch files
kubectl -n ip-platform-local exec -it deployment/sftp -- \
  find /home/pto_bulk/upload -maxdepth 4
```

### Step 2.7: Rebuilding After Local Code Changes

When you edit backend or frontend code and want to refresh your Minikube cluster:

```bash
# Ensure Docker CLI targets Minikube (or use `minikube image load` after building)
eval $(minikube -p minikube docker-env)

# Rebuild API and restart pod
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
kubectl -n ip-platform-local rollout restart deployment/ip-platform-api
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m

# Rebuild Web and restart pod
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend
kubectl -n ip-platform-local rollout restart deployment/ip-platform-web
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

### Step 2.8: Teardown & Restore Shell Environment

```bash
# Delete the namespace and all 6 deployments/services
kubectl delete -f infra/k8s/local-minikube.yaml

# IMPORTANT: Restore your shell's Docker CLI back to the host Docker daemon
# macOS / Linux:
eval $(minikube -p minikube docker-env -u)
# Windows PowerShell:
# & minikube -p minikube docker-env --shell powershell --unset | Invoke-Expression

# Optional: pause or completely destroy the Minikube cluster
minikube stop
# minikube delete
```

---

## Option 3: Running Locally with Docker Desktop's Built-in Kubernetes

If you already enabled Kubernetes in **Docker Desktop** (**Settings → Kubernetes → Enable Kubernetes**), you can deploy the exact same `infra/k8s/local-minikube.yaml` manifest without installing Minikube.

### Step 3.1: Confirm the `docker-desktop` Context Is Active

```bash
kubectl config use-context docker-desktop
kubectl get nodes -o wide
```

Ensure all nodes report `STATUS: Ready`. Note whether you are using Docker Desktop's **single-node `kubeadm`** cluster (one `docker-desktop` node) or **multi-node `kind`** cluster (`desktop-control-plane`, `desktop-worker`, `desktop-worker2`, `desktop-worker3`, etc.) — this determines whether local images need to be imported into the node `containerd` store.

### Step 3.2: Build Both Container Images on Host Docker

From the **repository root** (no `minikube docker-env` needed):

```bash
# Build .NET 11 Modular Monolith API
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend

# Build Angular 22 + Nginx SPA
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Build Standalone Mock Payment Gateway & Bank Simulator
docker build -f services/mock-bank-gateway/Dockerfile -t mock-bank-gateway:local services/mock-bank-gateway

# Confirm all images exist locally
docker images | grep -E "ip-platform|mock-bank-gateway"
```

> [!TIP]
> **Multi-node `kind` cluster note (`desktop-worker*` nodes):**
> Docker Desktop's multi-node `kind` cluster runs each node inside its own `containerd` container. `infra/k8s/local-minikube.yaml` uses `imagePullPolicy: Never`, so if you see `ErrImageNeverPull` on any pod after Step 3.3, import the images into every cluster node:
>
> **If `kind` CLI is installed:**
> ```bash
> kind load docker-image ip-platform-api:local --name desktop
> kind load docker-image ip-platform-web:local --name desktop
> ```
>
> **Without `kind` CLI (using `docker` + `ctr` directly — macOS/Linux):**
> ```bash
> for img in ip-platform-api:local ip-platform-web:local; do
>   for node in $(kubectl get nodes -o jsonpath='{.items[*].metadata.name}'); do
>     echo "Loading $img into $node..."
>     docker save "$img" | docker exec -i "$node" ctr -n k8s.io images import -
>   done
> done
> ```

*(On Docker Desktop's classic single-node `kubeadm` cluster, host-built images are immediately visible to kubelet with no import step.)*

### Step 3.3: Deploy to Namespace `ip-platform-local`

```bash
kubectl apply -f infra/k8s/local-minikube.yaml
```

Watch the pods start:

```bash
kubectl -n ip-platform-local get pods -w
```

Or wait for all 6 deployments to become ready:

```bash
kubectl -n ip-platform-local rollout status deployment/postgres --timeout=2m
kubectl -n ip-platform-local rollout status deployment/rabbitmq --timeout=2m
kubectl -n ip-platform-local rollout status deployment/azurite --timeout=2m
kubectl -n ip-platform-local rollout status deployment/sftp --timeout=2m
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

> [!NOTE]
> As with Minikube, `ip-platform-api` may briefly restart once (`RESTARTS: 1`) if it boots before `postgres` accepts TCP connections while applying EF Core 11 migrations on startup (`Database__ApplyMigrationsOnStartup=true`).

### Step 3.4: Access the Application & Verify Health

Forward the Nginx SPA service (which proxies `/api/` and `/health/` to `ip-platform-api:8080`):

```bash
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

In a second terminal, verify liveness, readiness, and tenant onboarding:

```bash
curl -s http://localhost:8080/health/live
echo ""
curl -s http://localhost:8080/health/ready
echo ""

curl -s -X POST http://localhost:8080/api/v1/tenants \
  -H "Content-Type: application/json" \
  -H "X-Actor-Id: system-docker-k8s" \
  -H "X-Role: SYSTEM" \
  -d '{
    "legalName": "Desktop K8s Robotics Inc.",
    "adminFullName": "Ada Lovelace",
    "billingEmail": "billing@desktopk8s.local",
    "countryCode": "US",
    "paymentMethodBrand": "VISA",
    "paymentMethodLast4": "4242",
    "paymentMethodToken": "tok_mock_desktop_k8s"
  }'
```

Open **[http://localhost:8080](http://localhost:8080)** in your browser. *(Optional: forward RabbitMQ UI with `kubectl -n ip-platform-local port-forward svc/rabbitmq 15672:15672` — login `guest` / `guest`.)*

> [!IMPORTANT]
> **Production Angular Build Behavior:** Just like Minikube, `frontend/Dockerfile` builds Angular with `defaultConfiguration: production` (`devMode: false`), hiding the top `DEV MODE` role-switcher banner. Use `curl` with `X-Actor-Id`, `X-Role`, and `X-Tenant-Id` headers against `http://localhost:8080/api/v1/*`, or use Option 1 (Docker Compose) for the interactive role switcher.

### Step 3.5: Rebuilding & Teardown

**Rebuild after code changes:**
```bash
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# (If using Docker Desktop's multi-node kind cluster, re-run the `ctr` import loop from Step 3.2)

kubectl -n ip-platform-local rollout restart deployment/ip-platform-api deployment/ip-platform-web
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

**Remove the app from Docker Desktop Kubernetes:**
```bash
kubectl delete -f infra/k8s/local-minikube.yaml
```

---

## Switching Between Modes & Running Automated Tests

### Avoiding Port & Docker Daemon Conflicts

- **Restore Docker context before switching back to Docker Compose or running `dotnet test`:** If `eval $(minikube -p minikube docker-env)` is still active in your terminal, `docker compose` and Testcontainers will target Minikube's internal daemon instead of your host Docker daemon. Run `eval $(minikube -p minikube docker-env -u)` or open a fresh terminal.
- **Stop conflicting port-forwards:** Docker Compose binds `5432`, `5672`, `15672`, `10000`–`10002`, and `2222` on `localhost`. Avoid forwarding Minikube's `svc/rabbitmq` (`15672`), `svc/postgres` (`5432`), or `svc/ip-platform-api` (`5080`) on the same ports while Docker Compose or host `dotnet run` is active.

### Running the 137-Test Automated Suite

Ensure your host Docker daemon is running (Testcontainers spins up ephemeral `postgres:16-alpine`, `rabbitmq:3-management-alpine`, `azurite`, and `atmoz/sftp` containers on random ports so it will not collide with `infra/docker-compose.yml`):

```bash
# Backend: 62 Unit + 44 NetArchTest + 22 Testcontainers Integration = 128 tests
cd backend
dotnet test IpPlatform.slnx

# Fast unit + architecture tests only (no Docker required)
dotnet test tests/IpPlatform.Payments.UnitTests
dotnet test tests/IpPlatform.ArchitectureTests

# Frontend: 9 Angular 22 Vitest tests + strict production build
cd ../frontend
npm test -- --watch=false && npm run build
```

---

## Configuration & Environment Variables Reference

All `.NET 11` settings follow standard ASP.NET Core double-underscore (`__`) environment variable syntax:

| Setting / Env Var | Docker Compose Default (`appsettings.json` + `Development`) | Minikube (`infra/k8s/local-minikube.yaml`) | Notes |
| :--- | :--- | :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | `Development` (pass on CLI) | `Development` | Enables `Database:ApplyMigrationsOnStartup` |
| `Database__ApplyMigrationsOnStartup` | `true` (via `appsettings.Development.json`) | `"true"` | Auto-migrates `ops`, `tenancy`, `docketing`, `payments` |
| `ConnectionStrings__DefaultConnection` | `Host=localhost;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password` | `Host=postgres;Port=5432;Database=ip_platform;Username=ip_user;Password=ip_local_dev_password` | Override `Port` if remapped in `infra/.env` |
| `RabbitMq__Host` / `RabbitMq__Port` | `localhost` / `5672` | `rabbitmq` / `5672` | Credentials default to `guest` / `guest` |
| `AzureBlob__ConnectionString` | `UseDevelopmentStorage=true` | `DefaultEndpointsProtocol=http;...BlobEndpoint=http://azurite:10000/devstoreaccount1;` | Container defaults to `ip-documents` (`CreateContainerIfNotExists=true`) |
| `Sftp__Host` / `Sftp__Port` | `localhost` / `2222` | `sftp` / `2222` | Credentials `pto_bulk` / `pto_local_pass`; subdirs under `/upload` auto-created |
| `Cors__AllowedOrigins__0` | `http://localhost:4200` | `http://localhost:8080` | Must match browser origin |
| `PaymentWebhooks__DefaultSecret` | `ip-platform-dev-webhook-hmac-secret-v1` (code default) | `ip-platform-dev-webhook-hmac-secret-v1` (code default) | Optional override per provider via `PaymentWebhooks__Secrets__<provider>` |

> [!NOTE]
> OpenPGP encryption/signing for NACHA, Virtual Card, and Positive Pay SFTP batches (`PgpCryptoService`) automatically generates ephemeral in-memory RSA-2048 keypairs in both Docker Compose and Minikube — no manual PGP key provisioning is required locally.

---

## Troubleshooting

| Symptom | Likely Cause | Fix |
| :--- | :--- | :--- |
| `docker compose up` fails with `port is already allocated` (e.g., `:5432`) | Another local PostgreSQL or RabbitMQ container is already bound to that host port | Stop the conflicting container (`docker ps`) **or** copy `infra/.env.example` → `infra/.env`, change `POSTGRES_PORT=5433`, and pass matching `ConnectionStrings__DefaultConnection` to `dotnet run`. |
| Angular (`:4200`) shows connection refused or CORS errors calling `:5080` | `dotnet run` started without `--urls http://localhost:5080` (defaults to `:5000`) | Restart the API with `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Host.Api --urls http://localhost:5080`. |
| API returns `500` / missing relation errors (`ops.audit_entries` does not exist) | `dotnet run` started without `ASPNETCORE_ENVIRONMENT=Development` (`ApplyMigrationsOnStartup` defaults to `false`) | Re-run with `ASPNETCORE_ENVIRONMENT=Development` (or `Database__ApplyMigrationsOnStartup=true`). |
| Minikube pod stuck in `ErrImageNeverPull` or `ImagePullBackOff` | Images were built on host Docker daemon instead of Minikube's daemon | Run `eval $(minikube -p minikube docker-env)` and rebuild both images, **or** run `minikube image load ip-platform-api:local` and `minikube image load ip-platform-web:local`. |
| Docker Desktop K8s (`kind` multi-node) pod stuck in `ErrImageNeverPull` | Host-built images were not imported into `desktop-control-plane` / `desktop-worker*` node `containerd` stores | Run the `docker save \| docker exec -i "$node" ctr -n k8s.io images import -` loop (or `kind load docker-image ...`) from Step 3.2. |
| `frontend/Dockerfile` fails during `npm run build` with native module / `esbuild` error | Stale host `node_modules/` copied into Linux build container | Ensure `frontend/.dockerignore` is present and excludes `node_modules/`, `dist/`, and `.angular/`, then rebuild with `--no-cache`. |
| `ip-platform-api` shows `CrashLoopBackOff` or `RESTARTS: 1` right after `kubectl apply` | API tried to apply migrations before `postgres` finished booting | Wait 15–30s for `postgres` readiness; check `kubectl -n ip-platform-local logs deployment/ip-platform-api` if it persists beyond 2 minutes. |
| `DEV MODE` role-switcher banner is missing at `http://localhost:8080` in Minikube | Expected behavior — `frontend/Dockerfile` builds Angular in `production` mode (`devMode: false`) | Use `curl` against `http://localhost:8080/api/v1/*` with `X-Actor-Id`/`X-Role`/`X-Tenant-Id`, or switch to Option 1 (Docker Compose) for the interactive banner. |
| `dotnet test` Testcontainers or `docker compose` fails after using Minikube | Shell still has `DOCKER_HOST` pointed at Minikube | Run `eval $(minikube -p minikube docker-env -u)` (or open a new terminal). |
| `/health/ready` reports `rabbitmq` or `blob_storage` `Unhealthy` | Backing container still starting or stopped | Check `docker compose -f infra/docker-compose.yml ps` (Option 1) or `kubectl -n ip-platform-local get pods` (Option 2) and inspect container logs. |

---

## Related Guides & References

- [01 — Developer Quickstart Guide](01-developer-quickstart.md) — End-to-end 3-minute UI tour across Onboarding, Docketing, Renewals, Card/ACH Rails, Treasury Batches, Positive Pay, and BAI2 Reconciliation
- [02 — API & Domain Cookbook (`BR-01`–`BR-09` + Slices 5–8)](02-api-and-domain-cookbook.md) — Copy-paste `curl` workflows and Mock PTO chaos modes
- [03 — Azure / AKS Deployment Runbook](03-azure-aks-deployment-runbook.md) — Production Terraform, Helm, Workload Identity, Private Link, and KEDA scaling
- [04 — Running Locally in Kubernetes (Minikube)](04-local-kubernetes-minikube.md) — Dedicated concise Minikube reference
- [As-Built Core System LLD](../architecture/LLD-core-system.md) — Full bounded context, 29-table schema, and 41-endpoint reference
