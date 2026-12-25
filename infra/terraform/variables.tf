variable "project_name" {
  description = "Short lowercase project prefix used for Azure resource naming."
  type        = string
  default     = "ipplat"
}

variable "environment" {
  description = "Deployment environment (staging or prod)."
  type        = string
  default     = "staging"

  validation {
    condition     = contains(["staging", "prod"], var.environment)
    error_message = "environment must be either 'staging' or 'prod'."
  }
}

variable "location" {
  description = "Azure region for all MVP resources."
  type        = string
  default     = "eastus2"
}

variable "aks_node_count" {
  description = "Initial node count for the default AKS system node pool."
  type        = number
  default     = 2
}

variable "aks_vm_size" {
  description = "VM SKU for AKS nodes."
  type        = string
  default     = "Standard_D4s_v5"
}

variable "postgres_sku_name" {
  description = "SKU for Azure Database for PostgreSQL Flexible Server."
  type        = string
  default     = "GP_Standard_D2s_v3"
}

variable "postgres_admin_login" {
  description = "PostgreSQL Flexible Server administrator login name."
  type        = string
  default     = "ip_pg_admin"
}

variable "k8s_namespace" {
  description = "Kubernetes namespace where the IP Platform workload runs."
  type        = string
  default     = "ip-platform"
}

variable "k8s_service_account_name" {
  description = "Kubernetes ServiceAccount name bound to AKS Workload Identity."
  type        = string
  default     = "ip-platform-api"
}

variable "tags" {
  description = "Common tags applied to all Azure resources."
  type        = map(string)
  default = {
    project    = "ip-platform-mvp"
    managed_by = "terraform"
  }
}
