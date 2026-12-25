---
name: 05-deployer
description: Package, validate, and deploy the MVP locally via Docker Compose and to Azure/AKS via Terraform and Helm. Use after 04-qa passes.
---

# 05 — Deployer Skill

## Use this skill when
- Standing up or updating the local Docker Compose environment (PostgreSQL, RabbitMQ, Azurite, Mock SFTP).
- Building containers and deploying to **Azure / AKS** (Azure Database for PostgreSQL, Azure Service Bus Premium, Azure Blob Storage, Key Vault).

## Instructions
1. Load `references/deployment-checklist.md`.
2. **Local Parity**: Verify `infra/docker-compose.yml` boots cleanly (`postgres:16`, `rabbitmq:3-management`, `azurite`, `atmoz/sftp`), EF Core 11 migrations apply cleanly, and `/health/ready` returns `200 OK`.
3. **Azure / AKS**:
   - Validate Terraform (`terraform fmt -check`, `terraform validate`, `terraform plan`).
   - Validate Helm charts (`helm lint`, `helm template`) with KEDA autoscaling on Azure Service Bus queue depth.
   - Confirm zero hardcoded secrets (all secrets sourced from Azure Key Vault via AKS Workload Identity).
4. **Documentation**: Update `README.md` after each phase if local setup, services, environment variables, ports, migrations, or test commands changed.
5. Output a **Deploy Gate (`READY` / `BLOCKED`)** with smoke-test results.
