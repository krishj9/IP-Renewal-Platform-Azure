# MVP QA Test Matrix

| Scenario | Channel / Module | Expected Outcome |
|---|---|---|
| Tenant Onboarding (`BR-01`) | Tenancy | `STANDARD` subscription active + $500 `SOFTWARE` invoice created |
| Grant PDF & Docketing (`BR-02`, `BR-09`) | Docketing + Blob | PDF stored with SHA-256 hash; deadline `UNVERIFIED` until human clicks Verify |
| Happy Path Sync Pay (`BR-03`–`BR-06`) | `Mock-API-PTO` (`SUCCESS`) | Receipt matched -> `CONFIRMED_PAID` -> next deadline rolled over -> itemized `RENEWAL` invoice |
| API Timeout (`BR-05`, `BR-07`) | `Mock-API-PTO` (`TIMEOUT`) | Stays `AWAITING_CONFIRMATION`; **no auto-retry**; Ops ticket created |
| Bulk Partial Fail (`BR-05`, `BR-07`) | `Mock-Bulk-PTO` (`PARTIAL_FAIL`) | 4 of 5 items `CONFIRMED_PAID`; 1 failed item routed to Ops queue |
| Agent Fee Variance (`BR-05`, `BR-07`) | `Mock-Agent-PTO` (`FEE_VARIANCE`) | Variance > tolerance routes to Ops queue until resolved |
| Cross-Tenant Access | All APIs + Documents | Tenant B requesting Tenant A's asset, invoice, or PDF returns `404`/`403` |
