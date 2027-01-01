# 04 — Running Locally in Kubernetes (Docker Desktop & Minikube)

Deploy the entire **IP & Trademark Management MVP** (`.NET 11` API, `Angular 22` SPA, standalone `mock-bank-gateway`, PostgreSQL 16, RabbitMQ 3, Azurite, and Mock SFTP) inside a local Kubernetes cluster — using either **Docker Desktop's built-in Kubernetes** or **Minikube** — without requiring an Azure account, Key Vault CSI, or Workload Identity.

> [!NOTE]
> The Helm chart under `infra/helm/ip-platform/` targets **Azure / AKS** (Key Vault CSI driver, Workload Identity, Azure Service Bus Premium, Azure Blob Storage, and KEDA). For local Kubernetes clusters (**Docker Desktop**, **Minikube**, or **kind**), use the self-contained manifest **`infra/k8s/local-minikube.yaml`**, which deploys all **7 services** into namespace `ip-platform-local` and keeps the exact same Service name (`ip-platform-api:8080`) expected by `frontend/nginx.conf`.

---

## Choose Your Local Cluster

| Option | Best For | Cluster Context | Image Visibility (`imagePullPolicy: Never`) |
| :--- | :--- | :--- | :--- |
| **[Option A: Docker Desktop Kubernetes](#using-docker-desktops-built-in-kubernetes)** | Recommended if Minikube is slow/unstable or you already run Docker Desktop (especially on macOS / Apple Silicon) | `docker-desktop` | Host-built images are visible immediately on single-node `kubeadm`; import into node `containerd` on multi-node `kind` |
| **[Option B: Minikube](#1-prerequisites)** | Users running an isolated Minikube VM/container | `minikube` | Build inside `minikube docker-env` or run `minikube image load` |

*(For day-to-day coding with hot reload and the `DEV MODE` role switcher, see Docker Compose in [00 — Local Setup Guide](00-local-setup-guide.md).)*

---

## Using Docker Desktop's Built-in Kubernetes

### A.1 Prerequisites & Enable Kubernetes in Docker Desktop

| Tool | Purpose | Check Command |
| :--- | :--- | :--- |
| **Docker Desktop** | Container engine + built-in local Kubernetes | `docker version` |
| **kubectl** | Kubernetes CLI (bundled with Docker Desktop) | `kubectl version --client` |

1. Open **Docker Desktop → Settings → Resources** and allocate at least **4 CPUs and 6–8 GB RAM** (so all 7 pods start smoothly without memory pressure).
2. Open **Docker Desktop → Settings → Kubernetes**, check **Enable Kubernetes**, and click **Apply & Restart**.
3. Wait until the Kubernetes indicator turns green, then verify the `docker-desktop` context and nodes:

```bash
kubectl config use-context docker-desktop
kubectl get nodes -o wide
```

> [!TIP]
> **Check your Docker Desktop cluster mode** — this determines whether Step A.3 is needed:
> - **Single-node `kubeadm`:** `kubectl get nodes` shows a single node named `docker-desktop`. Skip Step A.3.
> - **Multi-node `kind`:** `kubectl get nodes` shows nodes named `desktop-control-plane`, `desktop-worker`, `desktop-worker2`, etc. Complete Step A.3 so every node has the locally built images.

### A.2 Build All 3 Local Container Images on Host Docker

Run from the **repository root** (no `minikube docker-env` required):

```bash
# 1. .NET 11 Modular Monolith API
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend

# 2. Standalone Mock Payment Gateway & Bank Simulator (required by PaymentGateway__BaseUrl)
docker build -f services/mock-bank-gateway/Dockerfile -t mock-bank-gateway:local services/mock-bank-gateway

# 3. Angular 22 + Nginx SPA
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Confirm all 3 images exist locally
docker images | grep -E "ip-platform|mock-bank-gateway"
```

> [!IMPORTANT]
> **`mock-bank-gateway:local` is required:** `infra/k8s/local-minikube.yaml` wires `ip-platform-api` to `http://mock-bank-gateway:8090` with `imagePullPolicy: Never`. Building only the API and web images will leave `mock-bank-gateway` stuck in `ErrImageNeverPull`.

### A.3 Load Images into Nodes (Multi-Node `kind` Clusters Only)

Skip this step if `kubectl get nodes` shows only a single `docker-desktop` node (`kubeadm`).

If `kubectl get nodes` shows `desktop-control-plane` / `desktop-worker*`, each node runs its own `containerd` image store. Import all 3 images before deploying:

**Using `kind` CLI (if installed):**

```bash
kind load docker-image ip-platform-api:local --name desktop
kind load docker-image mock-bank-gateway:local --name desktop
kind load docker-image ip-platform-web:local --name desktop
```

**Without `kind` CLI (macOS / Linux bash or zsh):**

```bash
for img in ip-platform-api:local mock-bank-gateway:local ip-platform-web:local; do
  for node in $(kubectl get nodes -o jsonpath='{.items[*].metadata.name}'); do
    echo "Loading $img into $node..."
    docker save "$img" | docker exec -i "$node" ctr -n k8s.io images import -
  done
done
```

### A.4 Deploy to Namespace `ip-platform-local`

Apply **`infra/k8s/local-minikube.yaml`** (provisions `postgres`, `rabbitmq`, `azurite`, `sftp`, `mock-bank-gateway`, `ip-platform-api`, and `ip-platform-web`):

```bash
kubectl apply -f infra/k8s/local-minikube.yaml
```

Watch the pods start (`Ctrl+C` once all 7 show `1/1 Running`):

```bash
kubectl -n ip-platform-local get pods -w
```

Or wait for all 7 deployments to finish rolling out:

```bash
kubectl -n ip-platform-local rollout status deployment/postgres --timeout=2m
kubectl -n ip-platform-local rollout status deployment/rabbitmq --timeout=2m
kubectl -n ip-platform-local rollout status deployment/azurite --timeout=2m
kubectl -n ip-platform-local rollout status deployment/sftp --timeout=2m
kubectl -n ip-platform-local rollout status deployment/mock-bank-gateway --timeout=2m
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

> [!NOTE]
> **Brief initial restart is normal:** All 7 deployments start concurrently. If `ip-platform-api` or `mock-bank-gateway` boots before `postgres` starts accepting TCP connections, it may restart once (`RESTARTS: 1`) while applying migrations (`Database__ApplyMigrationsOnStartup=true` / `Database__EnsureCreatedOnStartup=true`) and then settle into `1/1 Running`.

### A.5 Access the Application

Forward the Angular 22 + Nginx service (Nginx proxies `/api/` and `/health/` to `ip-platform-api:8080`):

```bash
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

Open **[http://localhost:8080](http://localhost:8080)** in your browser.

Optional port-forwards (run in separate terminals):

```bash
# RabbitMQ Management UI -> http://localhost:15672 (guest / guest)
kubectl -n ip-platform-local port-forward svc/rabbitmq 15672:15672

# Standalone Mock Bank Gateway -> http://localhost:8090
kubectl -n ip-platform-local port-forward svc/mock-bank-gateway 8090:8090

# Direct .NET 11 API (bypassing Nginx) -> http://localhost:5080
kubectl -n ip-platform-local port-forward svc/ip-platform-api 5080:8080
```

> [!IMPORTANT]
> **Production Angular Build Behavior:** `frontend/Dockerfile` compiles the Angular 22 app with `defaultConfiguration: production` (`frontend/src/environments/environment.ts`), which sets `apiBaseUrl: ''` (so Nginx proxies `/api/` to `ip-platform-api:8080`) and `devMode: false` (hiding the `DEV MODE` role-switcher banner). To test role-specific flows, send `curl` requests with `X-Actor-Id`, `X-Role`, and `X-Tenant-Id` headers against `http://localhost:8080` (see [`02-api-and-domain-cookbook.md`](02-api-and-domain-cookbook.md)).

### A.6 Verify Health & Quick Smoke Test

In a second terminal (while `port-forward svc/ip-platform-web 8080:8080` is running):

```bash
# 1. Check liveness & readiness through Nginx -> ip-platform-api:8080
curl -s http://localhost:8080/health/live
echo ""
curl -s http://localhost:8080/health/ready
echo ""

# 2. Onboard a sample tenant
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

# 3. Verify Slice 5 mock payment rail modes
curl -s http://localhost:8080/api/v1/mocks/rails/modes \
  -H "X-Actor-Id: ops-docker-k8s" \
  -H "X-Role: PLATFORM_OPS"
```

Useful inspection commands:

```bash
# Tail .NET 11 API & OutboxRelayWorker logs
kubectl -n ip-platform-local logs -f deployment/ip-platform-api

# Tail Mock Bank Gateway logs
kubectl -n ip-platform-local logs -f deployment/mock-bank-gateway

# Check PostgreSQL schemas and payments tables
kubectl -n ip-platform-local exec -it deployment/postgres -- \
  psql -U ip_user -d ip_platform -c '\dn' -c '\dt payments.*'

# Inspect bulk CSV, PGP NACHA/Virtual Card, Positive Pay, and BAI2 files on Mock SFTP
kubectl -n ip-platform-local exec -it deployment/sftp -- ls -la /home/pto_bulk/upload
```

### A.7 Rebuild After Local Code Changes

```bash
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
docker build -f services/mock-bank-gateway/Dockerfile -t mock-bank-gateway:local services/mock-bank-gateway
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Multi-node kind clusters only: re-run Step A.3 so nodes pull the rebuilt image layers

kubectl -n ip-platform-local rollout restart \
  deployment/ip-platform-api \
  deployment/mock-bank-gateway \
  deployment/ip-platform-web

kubectl -n ip-platform-local rollout status deployment/mock-bank-gateway --timeout=2m
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

### A.8 Cleanup (Docker Desktop Kubernetes)

```bash
# Remove only the ip-platform-local namespace and all 7 deployments/services
kubectl delete -f infra/k8s/local-minikube.yaml
```

*(Optionally remove local images with `docker rmi ip-platform-api:local mock-bank-gateway:local ip-platform-web:local`.)*

---

## Option B — Minikube

The sections below cover deploying the same **`infra/k8s/local-minikube.yaml`** manifest to a standalone **Minikube** cluster.

## 1. Prerequisites

| Tool | Purpose | Check Command |
| :--- | :--- | :--- |
| **Docker** | Container runtime / build driver | `docker version` |
| **Minikube** | Local single-node Kubernetes cluster | `minikube version` |
| **kubectl** | Kubernetes CLI | `kubectl version --client` |

---

## 2. Start Minikube

Allocate at least 4 CPUs and 6 GB RAM so PostgreSQL, RabbitMQ, Azurite, SFTP, Mock Bank Gateway, `.NET 11`, and Nginx start smoothly together:

```bash
minikube start --driver=docker --cpus=4 --memory=6144
kubectl get nodes
```

---

## 3. Build Local Container Images Inside Minikube

Point your shell's Docker CLI at Minikube's internal daemon so images are built directly where kubelet can run them with `imagePullPolicy: Never`:

```bash
# macOS / Linux (bash or zsh)
eval $(minikube -p minikube docker-env)

# Build the .NET 11 Modular Monolith API
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend

# Build the Standalone Mock Payment Gateway & Bank Simulator
docker build -f services/mock-bank-gateway/Dockerfile -t mock-bank-gateway:local services/mock-bank-gateway

# Build the Angular 22 + Nginx SPA
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Confirm all 3 images exist inside Minikube
docker images | grep -E "ip-platform|mock-bank-gateway"
```

> **Alternative (`minikube image load`):** If you prefer building with your host Docker daemon instead of `docker-env`, build normally and then run:
> ```bash
> minikube image load ip-platform-api:local
> minikube image load mock-bank-gateway:local
> minikube image load ip-platform-web:local
> ```

---

## 4. Deploy to Namespace `ip-platform-local`

Apply **`infra/k8s/local-minikube.yaml`**, which provisions `postgres`, `rabbitmq`, `azurite`, `sftp`, `mock-bank-gateway`, `ip-platform-api`, and `ip-platform-web`:

```bash
kubectl apply -f infra/k8s/local-minikube.yaml
```

Watch the pods become `Running` and `Ready` (on startup, `ip-platform-api` runs in `Development` mode with `Database__ApplyMigrationsOnStartup=true`, automatically applying all 4 EF Core 11 schemas and `29` tables across `ops`, `tenancy`, `docketing`, and `payments` including Slices 5–8 payment rails, NACHA/Virtual Card batches, Positive Pay, and BAI2 3-way reconciliation tables):

```bash
kubectl -n ip-platform-local get pods -w
```

Wait for all deployments to complete:

```bash
kubectl -n ip-platform-local rollout status deployment/postgres --timeout=2m
kubectl -n ip-platform-local rollout status deployment/rabbitmq --timeout=2m
kubectl -n ip-platform-local rollout status deployment/azurite --timeout=2m
kubectl -n ip-platform-local rollout status deployment/sftp --timeout=2m
kubectl -n ip-platform-local rollout status deployment/mock-bank-gateway --timeout=2m
kubectl -n ip-platform-local rollout status deployment/ip-platform-api --timeout=3m
kubectl -n ip-platform-local rollout status deployment/ip-platform-web --timeout=2m
```

---

## 5. Access the Application & Verify Health

### Option A: Port-Forward (Recommended on macOS / Docker Driver)

```bash
# Forward the Angular 22 SPA (Nginx also proxies /api/ and /health/ to ip-platform-api:8080)
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

In a second terminal, verify readiness through the Nginx proxy:

```bash
curl -s http://localhost:8080/health/live
curl -s http://localhost:8080/health/ready
```

Open **[http://localhost:8080](http://localhost:8080)** in your browser.

Optional: port-forward the RabbitMQ Management UI (`guest` / `guest`):

```bash
kubectl -n ip-platform-local port-forward svc/rabbitmq 15672:15672
```

### Option B: `minikube service`

```bash
minikube service ip-platform-web -n ip-platform-local --url
```

> [!IMPORTANT]
> **Production Angular Build Behavior:** `frontend/Dockerfile` compiles the Angular 22 app with `defaultConfiguration: production` (`frontend/src/environments/environment.ts`), which sets `apiBaseUrl: ''` (so Nginx proxies `/api/` to `ip-platform-api:8080`) and `devMode: false` (hiding the `DEV MODE` role-switcher banner). To test API flows against Minikube, use `curl` with `X-Actor-Id`, `X-Role`, and `X-Tenant-Id` headers against `http://localhost:8080` (see [`02-api-and-domain-cookbook.md`](02-api-and-domain-cookbook.md)).

---

## 6. Quick Smoke Test Inside Minikube

```bash
# Onboard a sample tenant through the Nginx -> API proxy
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
```

### Useful Inspection Commands

```bash
# Tail .NET 11 API & OutboxRelayWorker logs
kubectl -n ip-platform-local logs -f deployment/ip-platform-api

# Inspect bulk CSV, PGP NACHA/Virtual Card, Positive Pay, and BAI2 files on Mock SFTP
kubectl -n ip-platform-local exec -it deployment/sftp -- ls -la /home/pto_bulk/upload

# Check applied PostgreSQL schemas and all 18 payments tables (Slices 3 & 5–8)
kubectl -n ip-platform-local exec -it deployment/postgres -- \
  psql -U ip_user -d ip_platform -c '\dn' -c '\dt payments.*'

# Verify Slice 5 mock payment rail modes through the Nginx -> API proxy
curl -s http://localhost:8080/api/v1/mocks/rails/modes \
  -H "X-Actor-Id: ops-minikube" \
  -H "X-Role: PLATFORM_OPS"
```

> See [As-Built Core System LLD](../architecture/LLD-core-system.md) and [02 — API & Domain Cookbook](02-api-and-domain-cookbook.md) for full Card/ACH, NACHA/Virtual Card SFTP, Positive Pay, and BAI2 3-way reconciliation `curl` recipes.

---

## 7. Cleanup

```bash
# Remove only the application namespace
kubectl delete -f infra/k8s/local-minikube.yaml

# (Optional) Restore your shell's Docker CLI to the host daemon
eval $(minikube docker-env -u)

# (Optional) Stop or delete the Minikube cluster
minikube stop
# minikube delete
```

---

## Troubleshooting

| Symptom | Likely Cause | Fix |
| :--- | :--- | :--- |
| `ErrImageNeverPull` on `mock-bank-gateway`, `ip-platform-api`, or `ip-platform-web` | Missing local image build, or images not imported into Docker Desktop's multi-node `kind` nodes / Minikube daemon | Verify all 3 images exist (`docker images \| grep -E "ip-platform\|mock-bank-gateway"`). On Docker Desktop multi-node `kind`, run **Step A.3**. On Minikube, rebuild under `eval $(minikube -p minikube docker-env)` or run `minikube image load`. |
| `ip-platform-api` or `mock-bank-gateway` shows `RESTARTS: 1` right after `kubectl apply` | Started before `postgres` finished accepting TCP connections | Wait 15–30s for `postgres` readiness; if it persists >2 min, check `kubectl -n ip-platform-local logs deployment/ip-platform-api`. |
| `port-forward` fails with `address already in use` on `8080` | Another local process or stale `port-forward` holds port `8080` | Forward to another local port (e.g., `kubectl -n ip-platform-local port-forward svc/ip-platform-web 18080:8080`) and browse `http://localhost:18080`. |
| `frontend/Dockerfile` fails during `npm run build` with native module / `esbuild` error | Stale host `node_modules/` copied into the Linux container | Confirm `frontend/.dockerignore` excludes `node_modules/`, `dist/`, and `.angular/`, then rebuild with `--no-cache`. |
| `DEV MODE` role-switcher banner missing at `http://localhost:8080` | Expected — `frontend/Dockerfile` uses Angular `production` configuration (`devMode: false`) | Test API roles with `curl` headers (`X-Actor-Id`, `X-Role`, `X-Tenant-Id`), or use Docker Compose from [00 — Local Setup Guide](00-local-setup-guide.md) for the interactive switcher. |
| `docker compose` or `dotnet test` fails after using Minikube | Shell `DOCKER_HOST` still points at Minikube | Run `eval $(minikube -p minikube docker-env -u)` (or open a new terminal). |
