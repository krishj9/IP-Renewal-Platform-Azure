#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# IP & Trademark Management MVP — Local-to-Azure Deployment Script
# Run this script from your terminal AFTER running `az login`.
#
# Usage:
#   ./infra/scripts/deploy-azure.sh \
#     --env staging \
#     --location eastus2 \
#     --state-rg rg-ipplat-tfstate \
#     --state-sa stipplattfstate01
#
# Optional flags:
#   --state-container <name>   (default: tfstate)
#   --namespace <k8s-ns>       (default: ip-platform)
#   --image-tag <tag>          (default: git short SHA or UTC timestamp)
#   --bootstrap-state          Create the remote Terraform state RG/SA/container if missing
#   --plan-only                Run terraform plan only (skip apply, image push, and Helm)
#   --skip-build               Skip Docker image build/push (redeploy existing tag)
# ==============================================================================

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

ENVIRONMENT="staging"
LOCATION="eastus2"
STATE_RG=""
STATE_SA=""
STATE_CONTAINER="tfstate"
K8S_NAMESPACE="ip-platform"
IMAGE_TAG=""
BOOTSTRAP_STATE=false
PLAN_ONLY=false
SKIP_BUILD=false

usage() {
  sed -n '4,22p' "$0" | sed 's/^# \{0,1\}//'
  exit 1
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --env) ENVIRONMENT="$2"; shift 2 ;;
    --location) LOCATION="$2"; shift 2 ;;
    --state-rg) STATE_RG="$2"; shift 2 ;;
    --state-sa) STATE_SA="$2"; shift 2 ;;
    --state-container) STATE_CONTAINER="$2"; shift 2 ;;
    --namespace) K8S_NAMESPACE="$2"; shift 2 ;;
    --image-tag) IMAGE_TAG="$2"; shift 2 ;;
    --bootstrap-state) BOOTSTRAP_STATE=true; shift ;;
    --plan-only) PLAN_ONLY=true; shift ;;
    --skip-build) SKIP_BUILD=true; shift ;;
    -h|--help) usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

if [[ "${ENVIRONMENT}" != "staging" && "${ENVIRONMENT}" != "prod" ]]; then
  echo "ERROR: --env must be 'staging' or 'prod'." >&2
  exit 1
fi

if [[ -z "${STATE_RG}" || -z "${STATE_SA}" ]]; then
  echo "ERROR: --state-rg and --state-sa are required for remote Terraform state." >&2
  usage
fi

if [[ -z "${IMAGE_TAG}" ]]; then
  if git -C "${REPO_ROOT}" rev-parse --short HEAD >/dev/null 2>&1; then
    IMAGE_TAG="$(git -C "${REPO_ROOT}" rev-parse --short HEAD)"
  else
    IMAGE_TAG="$(date -u +%Y%m%d%H%M%S)"
  fi
fi

echo "==> Checking local CLI prerequisites..."
REQUIRED_TOOLS=(az terraform helm kubectl)
if [[ "${PLAN_ONLY}" == false && "${SKIP_BUILD}" == false ]]; then
  REQUIRED_TOOLS+=(docker)
fi

for tool in "${REQUIRED_TOOLS[@]}"; do
  if ! command -v "${tool}" >/dev/null 2>&1; then
    echo "ERROR: Required CLI '${tool}' is not installed or not on PATH." >&2
    exit 1
  fi
done

echo "==> Verifying Azure CLI session..."
if ! az account show >/dev/null 2>&1; then
  echo "ERROR: Not authenticated to Azure. Run 'az login' and select your subscription first." >&2
  exit 1
fi

SUBSCRIPTION_NAME="$(az account show --query name -o tsv)"
SUBSCRIPTION_ID="$(az account show --query id -o tsv)"
echo "    Active subscription: ${SUBSCRIPTION_NAME} (${SUBSCRIPTION_ID})"

if [[ "${BOOTSTRAP_STATE}" == true ]]; then
  echo "==> Ensuring Terraform state Storage Account (${STATE_RG}/${STATE_SA}/${STATE_CONTAINER})..."
  az group create --name "${STATE_RG}" --location "${LOCATION}" --output none
  if ! az storage account show --name "${STATE_SA}" --resource-group "${STATE_RG}" >/dev/null 2>&1; then
    az storage account create \
      --name "${STATE_SA}" \
      --resource-group "${STATE_RG}" \
      --location "${LOCATION}" \
      --sku Standard_LRS \
      --encryption-services blob \
      --min-tls-version TLS1_2 \
      --allow-blob-public-access false \
      --output none
  fi
  az storage container create \
    --name "${STATE_CONTAINER}" \
    --account-name "${STATE_SA}" \
    --auth-mode login \
    --output none
fi

TF_DIR="${REPO_ROOT}/infra/terraform"
TF_VARS_ARGS=(-var="environment=${ENVIRONMENT}" -var="location=${LOCATION}" -var="k8s_namespace=${K8S_NAMESPACE}")
if [[ -f "${TF_DIR}/environments/${ENVIRONMENT}.tfvars" ]]; then
  TF_VARS_ARGS=(-var-file="environments/${ENVIRONMENT}.tfvars" "${TF_VARS_ARGS[@]}")
fi

echo "==> Initializing and validating Terraform..."
pushd "${TF_DIR}" >/dev/null
terraform fmt -check -recursive
terraform init -upgrade \
  -backend-config="resource_group_name=${STATE_RG}" \
  -backend-config="storage_account_name=${STATE_SA}" \
  -backend-config="container_name=${STATE_CONTAINER}" \
  -backend-config="key=ip-platform-${ENVIRONMENT}.tfstate"
terraform validate

echo "==> Planning Azure infrastructure (${ENVIRONMENT})..."
terraform plan -out="tfplan-${ENVIRONMENT}" "${TF_VARS_ARGS[@]}"

if [[ "${PLAN_ONLY}" == true ]]; then
  echo "==> --plan-only specified. Stopping after terraform plan."
  rm -f "tfplan-${ENVIRONMENT}"
  popd >/dev/null
  exit 0
fi

echo "==> Applying Terraform plan..."
terraform apply "tfplan-${ENVIRONMENT}"
rm -f "tfplan-${ENVIRONMENT}"

RG_NAME="$(terraform output -raw resource_group_name)"
AKS_NAME="$(terraform output -raw aks_cluster_name)"
ACR_NAME="$(terraform output -raw acr_name)"
ACR_SERVER="$(terraform output -raw acr_login_server)"
KV_NAME="$(terraform output -raw key_vault_name)"
WI_CLIENT_ID="$(terraform output -raw workload_identity_client_id)"
TENANT_ID="$(terraform output -raw tenant_id)"
SB_NAMESPACE="$(terraform output -raw service_bus_namespace)"
STORAGE_ACCOUNT="$(terraform output -raw storage_account_name)"
popd >/dev/null

if [[ "${SKIP_BUILD}" == false ]]; then
  echo "==> Logging into ACR (${ACR_NAME}) and pushing linux/amd64 images (tag: ${IMAGE_TAG})..."
  az acr login --name "${ACR_NAME}"

  docker buildx build \
    --platform linux/amd64 \
    -f "${REPO_ROOT}/backend/src/Host.Api/Dockerfile" \
    -t "${ACR_SERVER}/ip-platform-api:${IMAGE_TAG}" \
    --push \
    "${REPO_ROOT}/backend"

  docker buildx build \
    --platform linux/amd64 \
    -f "${REPO_ROOT}/frontend/Dockerfile" \
    -t "${ACR_SERVER}/ip-platform-web:${IMAGE_TAG}" \
    --push \
    "${REPO_ROOT}/frontend"
fi

echo "==> Fetching AKS credentials (${RG_NAME}/${AKS_NAME})..."
az aks get-credentials \
  --resource-group "${RG_NAME}" \
  --name "${AKS_NAME}" \
  --overwrite-existing

echo "==> Linting and deploying Helm chart to namespace '${K8S_NAMESPACE}'..."
helm lint "${REPO_ROOT}/infra/helm/ip-platform"

helm upgrade --install ip-platform "${REPO_ROOT}/infra/helm/ip-platform" \
  --namespace "${K8S_NAMESPACE}" \
  --create-namespace \
  --atomic \
  --wait \
  --timeout 10m \
  --set global.environment="${ENVIRONMENT}" \
  --set api.image.repository="${ACR_SERVER}/ip-platform-api" \
  --set api.image.tag="${IMAGE_TAG}" \
  --set web.image.repository="${ACR_SERVER}/ip-platform-web" \
  --set web.image.tag="${IMAGE_TAG}" \
  --set serviceAccount.workloadIdentityClientId="${WI_CLIENT_ID}" \
  --set azure.tenantId="${TENANT_ID}" \
  --set azure.keyVaultName="${KV_NAME}" \
  --set azure.serviceBusNamespace="${SB_NAMESPACE}" \
  --set azure.storageAccountName="${STORAGE_ACCOUNT}"

echo "==> Verifying Kubernetes rollouts..."
kubectl -n "${K8S_NAMESPACE}" rollout status deployment/ip-platform-api --timeout=5m
kubectl -n "${K8S_NAMESPACE}" rollout status deployment/ip-platform-web --timeout=5m

echo "==> Deployment complete! Environment=${ENVIRONMENT}, ImageTag=${IMAGE_TAG}"
