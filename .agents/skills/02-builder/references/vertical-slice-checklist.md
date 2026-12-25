# Builder Vertical-Slice Checklist

- [ ] `Domain` project has zero EF Core, ASP.NET, or Azure SDK references.
- [ ] Every repository query filters by `tenant_id`.
- [ ] All monetary fields use `Money` (`AmountMinorUnits` + `Currency`).
- [ ] State transitions validate preconditions inside the Aggregate (not in controllers).
- [ ] Outbox message + Audit entry commit in the same `IUnitOfWork.SaveChangesAsync()` call.
- [ ] Mock PTO adapters support deterministic `simulate_mode` toggles.
- [ ] Angular 22 UI uses Standalone Components, Signal Forms, and `MoneyPipe`.
