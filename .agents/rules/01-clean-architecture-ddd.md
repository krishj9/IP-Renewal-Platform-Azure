# Rule: .NET 11 Clean Architecture & DDD Invariants

- **Target Runtime**: `.NET 11` (C#), ASP.NET Core 11 Minimal APIs, EF Core 11 (Npgsql).
- **The Dependency Rule**: Dependencies point strictly inward:
  - `Domain` -> Zero external NuGet or framework dependencies (pure .NET 11 BCL only).
  - `Application` -> Depends ONLY on `Domain`. Defines MediatR Commands/Queries, DTOs, and Port Interfaces (`IRepository<T>`, `IUnitOfWork`, `IPtoPaymentGateway`, `IFileStorageService`).
  - `Infrastructure` -> Implements `Application` ports using EF Core 11, MassTransit (RabbitMQ/ASB), Azure Blob Storage/Azurite, and Mock PTO adapters.
  - `Host.Api` -> Thin presentation and DI composition root only. Zero business logic.
- **Bounded Context Isolation**: Modules (`Tenancy`, `Docketing`, `Payments`, `OpsAudit`) own separate PostgreSQL schemas (`tenancy`, `docketing`, `payments`, `ops`). Cross-module communication happens ONLY via integration events or explicit Application contracts—never by joining tables across schemas or referencing another module's `Infrastructure`.
- **Persistence**: Always use Repository + Unit of Work (`IUnitOfWork`) so Aggregate updates, Outbox messages, and Audit entries commit atomically in one transaction.
- **Architecture Tests**: `NetArchTest` must enforce these boundaries in CI.
