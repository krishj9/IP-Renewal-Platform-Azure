# Rule: Financial Safety & Tenant Isolation Invariants

1. **Tenant Isolation**: Every domain table and repository query MUST filter by `tenant_id`. Missing `tenant_id` scoping is a Critical security defect.
2. **Integer Minor Units Only**: Never use `float` or `double` for money. Always use the `Money` Value Object (`long AmountMinorUnits`, `string Currency`).
3. **No Silent Payments**: Outbound PTO dispatch is forbidden unless the `RenewalOrder` has both `INSTRUCTED_PAY` (IP Manager) and `APPROVED` (Finance Approver).
4. **"Sent" Is Not "Paid"**: Never transition a `RenewalOrder` to `CONFIRMED_PAID` upon submission. Only `ReconcileReceiptCommand` with a verified receipt may set `CONFIRMED_PAID`.
5. **Never Auto-Retry Timeouts**: On `TimeoutException` or ambiguous PTO responses, transition to `AWAITING_CONFIRMATION` and schedule a status check or route to Ops. Never blindly re-submit with a new payment.
6. **Immutable Audit Trail**: Every deadline edit, instruction, approval, and payment state transition must write an insert-only `ops.audit_entries` record with `actor_id`, `before_json`, `after_json`, and timestamp.
7. **Honest Accounting**: Always separate `SUBSCRIPTION` and `PLATFORM_SERVICE_FEE` from `PASS_THROUGH_PTO_FEE` and `PASS_THROUGH_AGENT_FEE` on invoices.
