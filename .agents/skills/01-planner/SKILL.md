---
name: 01-planner
description: Break BRD and SAD requirements into small, vertical-slice implementation plans with clear acceptance criteria and test gates. Use at the start of every feature or sprint.
---

# 01 — Planner Skill

## Use this skill when
- Starting a new MVP feature (`BR-01` through `BR-09`) or refactoring an existing module.
- Scoping work before invoking `02-builder`.

## Instructions
1. Read `docs/ip_platform_domain_primer_and_brd.md` and `docs/ip_platform_mvp_sad.md` for the target `BR-xx` requirement.
2. Load `references/task-template.md` and produce a concise vertical-slice plan covering:
   - Affected Bounded Context(s) and PostgreSQL schema changes.
   - Domain Aggregates, Value Objects, and Domain Events.
   - Application Commands/Queries and Port Interfaces.
   - Infrastructure adapters (EF Core 11, MassTransit, Blob Storage, Mock PTO).
   - API endpoints and Angular 22 UI views.
   - Explicit test cases (happy path + failure modes).
3. Keep each slice small enough to build, review, and test in one pass.
4. Do NOT write production code in this step. Output the plan for user/builder handoff.
