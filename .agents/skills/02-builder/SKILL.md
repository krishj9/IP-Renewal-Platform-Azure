---
name: 02-builder
description: Implement vertical slices across .NET 11 Clean Architecture backend, PostgreSQL/EF Core 11, MassTransit, Mock PTO adapters, and Angular 22 frontend. Use after 01-planner produces an approved plan.
---

# 02 — Builder Skill

## Use this skill when
- Implementing an approved plan from `01-planner`.
- Fixing defects raised by `03-reviewer` or `04-qa`.

## Instructions
1. Review `.agents/rules/01-clean-architecture-ddd.md`, `02-financial-safety-invariants.md`, and `03-angular22-frontend.md`.
2. Load `references/vertical-slice-checklist.md`.
3. Build **inside-out** following Clean Architecture:
   - Step 1: `Domain` entities, Value Objects (`Money`), and state-transition methods with unit tests.
   - Step 2: `Application` MediatR handlers, validators, and Port interfaces.
   - Step 3: `Infrastructure` EF Core 11 configurations/migrations, Repositories, Outbox, MassTransit consumers, Blob Storage (`IFileStorageService`), and Mock PTO adapters.
   - Step 4: `Host.Api` thin Minimal API endpoints with `X-Tenant-Id` and `X-Role` enforcement.
   - Step 5: `Angular 22` standalone components and Signal Forms.
4. Run `dotnet build` and `ng build` to confirm zero compiler errors before handing off to `03-reviewer`.
