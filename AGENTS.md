# Workspace Agent Instructions — IP & Trademark Management MVP

You are building an enterprise IP & Trademark Management MVP modeled after `docs/ip_platform_domain_primer_and_brd.md` (BRD: `BR-01` to `BR-09`) and `docs/ip_platform_mvp_sad.md` (SAD: `.NET 11`, Clean Architecture, DDD, `Angular 22`, PostgreSQL, MassTransit, Azure/AKS).

## Mandatory Delivery Loop
Every feature or vertical slice MUST pass through these 5 skills in order. Do not skip gates:

1. **01-planner** (`.agents/skills/01-planner/SKILL.md`): Produces a small, testable vertical-slice plan tied to a specific `BR-xx` ID.
2. **02-builder** (`.agents/skills/02-builder/SKILL.md`): Implements Domain, Application, Infrastructure, API, and Angular 22 UI strictly following `.agents/rules/`.
3. **03-reviewer** (`.agents/skills/03-reviewer/SKILL.md`): Audits the diff for Clean Architecture violations, tenant-isolation leaks, and financial-safety bugs. Blocks merge on any Critical/High issue.
4. **04-qa** (`.agents/skills/04-qa/SKILL.md`): Runs unit tests, `NetArchTest` fitness tests, Testcontainers integration tests, and Mock PTO failure-mode tests.
5. **05-deployer** (`.agents/skills/05-deployer/SKILL.md`): Verifies local Docker Compose parity and updates Terraform/Helm manifests for Azure/AKS.

## Non-Negotiable Workspace Standards
- Always read `.agents/rules/` before writing or reviewing code.
- Never invent Phase 2 features (OCR, ML valuation, LEDES, Elasticsearch) unless explicitly requested.
- Update `README.md` after each phase if needed (e.g., new local services, ports, environment variables, migrations, or run/test commands).
- Every task must end with a clear **Gate Status (`PASS` / `FAIL`)** and the exact command output proving verification.
