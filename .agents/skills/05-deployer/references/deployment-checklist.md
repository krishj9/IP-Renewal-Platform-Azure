# Deployment Pre-Flight Checklist (Local & Azure/AKS)

## Local Docker Compose
- [ ] `postgres:16`, `rabbitmq:3-management`, `azurite`, and `atmoz/sftp` containers healthy.
- [ ] `.NET 11` API starts with MassTransit bound to RabbitMQ and `IFileStorageService` bound to Azurite.
- [ ] `Angular 22` SPA connects to API and `/health/ready` returns `200 OK`.
- [ ] `README.md` updated if local run instructions, ports, services, env vars, or test commands changed in this phase.

## Azure / AKS
- [ ] Terraform state remote in Azure Storage; `terraform validate` passes.
- [ ] AKS Workload Identity configured for Key Vault, Azure Service Bus, and Blob Storage (zero static keys).
- [ ] Private Link enabled for PostgreSQL Flexible Server, Service Bus, Key Vault, and Blob Storage.
- [ ] MassTransit transport switched from RabbitMQ to Azure Service Bus via Helm values only.
- [ ] KEDA `ScaledObject` configured for Payment Orchestrator on ASB queue depth.
