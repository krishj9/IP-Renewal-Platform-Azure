---
name: 04-qa
description: Execute unit tests, NetArchTest fitness tests, Testcontainers integration tests, and Mock PTO failure-mode verification. Use after 03-reviewer approves a slice.
---

# 04 — QA Skill

## Use this skill when
- Verifying a reviewed slice before deployment or moving to the next sprint slice.

## Instructions
1. Load `references/test-matrix.md`.
2. Execute the automated test suite:
   - `dotnet test` (Domain unit tests, `NetArchTest` architecture fitness tests, Testcontainers PostgreSQL/RabbitMQ/Azurite integration tests).
   - `ng test` / Playwright E2E checks for Angular 22 flows.
3. Verify all **Mock PTO failure modes** (`TIMEOUT`, `INSUFFICIENT_FUNDS`, `PARTIAL_FAIL`, `FEE_VARIANCE`) to confirm:
   - Zero duplicate payments on timeout.
   - Partial batch failures isolate only failed items to the Ops queue.
   - Grant PDF upload and Receipt PDF download enforce `tenant_id` isolation.
4. Report a **QA Gate (`PASS` / `FAIL`)** with exact test counts and failure logs. Route any `FAIL` back to `02-builder`.
