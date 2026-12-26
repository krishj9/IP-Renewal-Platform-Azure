# 04 — Running Locally in Kubernetes (Minikube)

Deploy the entire **IP & Trademark Management MVP** (`.NET 11` API, `Angular 22` SPA, PostgreSQL 16, RabbitMQ 3, Azurite, and Mock SFTP) inside a local **Minikube** cluster without requiring an Azure account, Key Vault CSI, or Workload Identity.

> [!NOTE]
> The Helm chart under `infra/helm/ip-platform/` targets **Azure / AKS** (Key Vault CSI driver, Workload Identity, Azure Service Bus Premium, Azure Blob Storage, and KEDA). For local Kubernetes clusters such as Minikube, kind, or **Docker Desktop's built-in Kubernetes**, use the self-contained manifest **`infra/k8s/local-minikube.yaml`**, which keeps the exact same Service name (`ip-platform-api:8080`) expected by `frontend/nginx.conf`.
>
> **Already using Docker Desktop's built-in Kubernetes?** Skip Steps 2–3 and jump to **[Using Docker Desktop's Built-in Kubernetes](#using-docker-desktops-built-in-kubernetes)** below (or see the unified [00 — Local Setup Guide](00-local-setup-guide.md)).

---

## Using Docker Desktop's Built-in Kubernetes

If you already enabled Kubernetes in Docker Desktop (`docker-desktop` context):

```bash
# 1. Verify context and nodes
kubectl config use-context docker-desktop
kubectl get nodes -o wide

# 2. Build both images on host Docker (from repository root; no `minikube docker-env` needed)
docker build -f backend/src/Host.Api/Dockerfile -t ip-platform-api:local backend
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# 3. Multi-node kind clusters only (nodes named `desktop-control-plane`, `desktop-worker*`):
#    Load the host-built images into each node's containerd store (not needed on single-node kubeadm)
for img in ip-platform-api:local ip-platform-web:local; do
  for node in $(kubectl get nodes -o jsonpath='{.items[*].metadata.name}'); do
    docker save "$img" | docker exec -i "$node" ctr -n k8s.io images import -
  done
done

# 4. Deploy, wait, and access via port-forward -> http://localhost:8080
kubectl apply -f infra/k8s/local-minikube.yaml
kubectl -n ip-platform-local get pods -w
# Once Ready, open a second terminal:
kubectl -n ip-platform-local port-forward svc/ip-platform-web 8080:8080
```

Then continue with **[Section 5](#5-access-the-application--verify-health)** (`curl http://localhost:8080/health/ready`), **[Section 6](#6-quick-smoke-test-inside-minikube)** (smoke test & inspection), and **`kubectl delete -f infra/k8s/local-minikube.yaml`** to clean up.

---

## 1. Prerequisites

| Tool | Purpose | Check Command |
| :--- | :--- | :--- |
| **Docker** | Container runtime / build driver | `docker version` |
| **Minikube** | Local single-node Kubernetes cluster | `minikube version` |
| **kubectl** | Kubernetes CLI | `kubectl version --client` |

---

## 2. Start Minikube

Allocate at least 4 CPUs and 6 GB RAM so PostgreSQL, RabbitMQ, Azurite, SFTP, `.NET 11`, and Nginx start smoothly together:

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

# Build the Angular 22 + Nginx SPA
docker build -f frontend/Dockerfile -t ip-platform-web:local frontend

# Confirm both images exist inside Minikube
docker images | grep ip-platform
```

> **Alternative (`minikube image load`):** If you prefer building with your host Docker daemon instead of `docker-env`, build normally and then run:
> ```bash
> minikube image load ip-platform-api:local
> minikube image load ip-platform-web:local
> ```

---

## 4. Deploy to Namespace `ip-platform-local`

Apply **`infra/k8s/local-minikube.yaml`**, which provisions `postgres`, `rabbitmq`, `azurite`, `sftp`, `ip-platform-api`, and `ip-platform-web`:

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
