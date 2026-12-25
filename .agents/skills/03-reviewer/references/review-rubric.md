# Code & Architecture Review Rubric

| Severity | Trigger Examples | Gate Action |
|---|---|---|
| **CRITICAL** | Missing `tenant_id` filter; float/double money math; auto-retrying PTO timeout; bypassing Finance approval | **BLOCK (`REQUEST_CHANGES`)** |
| **HIGH** | Clean Architecture dependency violation; missing Outbox/Audit in transaction; cross-schema SQL join | **BLOCK (`REQUEST_CHANGES`)** |
| **MEDIUM** | Missing input validation; incomplete error handling; missing Angular Signal Form typing | Fix before QA |
| **LOW** | Naming, minor readability, or formatting improvements | Optional / Non-blocking |
