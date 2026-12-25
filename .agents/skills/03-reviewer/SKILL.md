---
name: 03-reviewer
description: Perform strict code and architecture reviews checking Clean Architecture boundaries, DDD invariants, tenant isolation, and financial safety. Use after 02-builder completes a slice.
---

# 03 — Reviewer Skill

## Use this skill when
- Reviewing code changes produced by `02-builder` before QA and merge.

## Instructions
1. Inspect the full diff against `.agents/rules/` and `references/review-rubric.md`.
2. Specifically audit for:
   - **Clean Architecture leaks**: `Domain` referencing `Infrastructure` or EF Core; business rules placed in API endpoints.
   - **Tenant isolation**: Any query or Blob Storage download missing `tenant_id` validation.
   - **Financial safety**: Float/double money math, missing Finance approval checks, premature `CONFIRMED_PAID` status, or auto-retrying PTO timeouts.
   - **Angular 22 quality**: Legacy `NgModules`, `any` types, or raw client-side money math.
3. Output a structured review report with severity (`CRITICAL`, `HIGH`, `MEDIUM`, `LOW`) and a final **Gate Decision (`APPROVE` or `REQUEST_CHANGES`)**.
4. If `REQUEST_CHANGES`, route exact file/line fixes back to `02-builder`.
