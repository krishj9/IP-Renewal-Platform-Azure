# Rule: Angular 22 Frontend Standards

- **Version & Style**: Use **Angular 22** with Standalone Components, Signals, and **Signal Forms** (no legacy `NgModules` or untyped reactive forms).
- **Strict TypeScript**: `strict: true` enabled; no `any` types in API models or component state.
- **Feature-First Structure**: Organize under `src/app/features/{onboarding,portfolio,renewals,ops}` with shared HTTP/auth/tenant interceptors in `src/app/core/`.
- **Role-Aware UI**: Pass `X-Tenant-Id`, `X-Actor-Id`, and `X-Role` headers via an HTTP interceptor (with a dev role-switcher banner in local/sandbox mode to test Admin, IP Manager, Finance, and Ops flows easily).
- **Money Display**: Backend returns integer minor units (`amount_minor_units`) + `currency`; format in UI using a dedicated `MoneyPipe` (`Intl.NumberFormat`), never raw float arithmetic.
