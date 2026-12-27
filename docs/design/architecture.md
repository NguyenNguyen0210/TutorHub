# Architecture Overview

[Docs Hub](../README.md) | [Database Design](database-design.md) | [ADRs](../adr/0001-clean-architecture.md)

## Repository Layout

```text
TutorHub/
├── .github/workflows/       # CI pipeline (backend build/test + frontend lint/test/build)
├── backend/
│   ├── src/
│   │   ├── TutorHub.Domain/         # Core entities, enums, domain services (zero external deps)
│   │   ├── TutorHub.Application/    # Vertical-slice use cases, CQRS handlers, validators, abstractions
│   │   ├── TutorHub.Infrastructure/ # EF Core/Postgres, Redis, Object Storage, VNPay, MailKit, background jobs
│   │   └── TutorHub.Api/            # Controllers, SignalR hub, Serilog, CORS, Auth, Idempotency
│   ├── tests/
│   │   ├── TutorHub.Domain.UnitTests/
│   │   ├── TutorHub.Application.UnitTests/
│   │   ├── TutorHub.Infrastructure.UnitTests/
│   │   ├── TutorHub.ArchitectureTests/
│   │   └── TutorHub.Api.IntegrationTests/
│   ├── Directory.Build.props        # net10.0, Nullable=enable, TreatWarningsAsErrors=true
│   ├── Directory.Packages.props     # Central Package Management (CPM)
│   ├── TutorHub.sln
│   └── Dockerfile
├── frontend/
│   ├── src/
│   │   ├── app/             # App root, router, route guards, layouts
│   │   ├── features/        # Business-capability modules (pages, components, api, utils, store)
│   │   └── shared/          # Reusable UI primitives, API client, SignalR connection, config, styles
│   └── test/                # Node test runner suite (*.test.mjs)
├── docs/                    # Docs as Code (requirements, design, adr, development, operations, user)
└── scripts/                 # Optional local utilities, ignored by Git
    ├── seed/
    ├── development/
    └── testing/
```

## System & Dependency Architecture

```mermaid
flowchart TB
    Client[React 18 SPA] -->|REST + X-Correlation-ID| Api[TutorHub.Api]
    Client -->|WebSockets / SignalR| Api
    Api --> App[TutorHub.Application]
    Api --> Infra[TutorHub.Infrastructure]
    Infra --> App
    App --> Domain[TutorHub.Domain]
    Infra --> Domain
    Infra --> PG[(PostgreSQL 16)]
    Infra --> Redis[(Redis 7)]
    Infra --> Storage[Object Storage]
    Infra --> VNPay[VNPay 2.1.0]
    Infra --> SMTP[MailKit SMTP]
```

## Layer Responsibilities & Dependency Rules

These rules are enforced automatically by `TutorHub.ArchitectureTests` (`DependencyRulesTests.cs`):

1. **`TutorHub.Domain`**
   - Pure .NET 10 domain model: entities, state machines, enums, and domain calculators (`PlatformFeeCalculator`, `EnrollmentSessionAllocator`, `DisputeFinancialCalculator`, `SessionSchedulingRules`).
   - Must **not** reference `TutorHub.Application`, `TutorHub.Infrastructure`, `TutorHub.Api`, `Microsoft.AspNetCore.*`, or `Serilog`.
2. **`TutorHub.Application`**
   - Organized by **business capability** under `Features/` (`Auth`, `Bookings`, `Categories`, `Conversations`, `Disputes`, `Enrollments`, `LearningRecords`, `Media`, `Notifications`, `Payments`, `PlatformSettings`, `Reports`, `Reviews`, `Services`, `Sessions`, `StudentWallets`, `Subjects`, `Transactions`, `TutorApplications`, `Tutors`, `Users`, `Wallets`, `Wishlist`, `Administration`).
   - Handlers save in-app notifications with business changes and await email and SignalR after commit. See [ADR-0008](../adr/0008-direct-notifications.md).
   - `Features/Reminders` schedules and cancels reminders in the same transaction as the session change. The infrastructure worker scans due reminders and uses the same delivery service.
   - Public tutor profiles and service details read PostgreSQL on each request. The handlers check visibility for the current viewer and exclude removed reviews.
   - MediatR pipeline runs `LoggingBehavior<,>` then `ValidationBehavior<,>`.
   - Uses abstractions under `Abstractions/` (`IAppDbContext`, `ITransactionLock`, `ICurrentUserService`, `IEmailSender`, `IPaymentGateway`, `IObjectStorageService`, `IIdempotencyStore`, `IClock`).
   - Must **not** reference `TutorHub.Infrastructure`, `TutorHub.Api`, or `Serilog`.
3. **`TutorHub.Infrastructure`**
   - Implements persistence (`AppDbContext`), concurrency (`PostgresTransactionLock`), Redis storage for password-reset OTP/tokens (`PasswordResetOtpStore`, the only current Redis feature; core business data and idempotency records live in PostgreSQL), VNPay, S3-compatible object storage, MailKit email, and 5 hosted background jobs (`AutoPayoutJob`, `BookingTimeoutBackgroundService`, `SessionReminderJob`, `RefreshTokenCleanupJob`, `IdempotencyCleanupJob`).
   - Must **not** reference `TutorHub.Api`.
4. **`TutorHub.Api`**
   - Composition root and inbound adapter layer: REST controllers (`Controllers/`, `Controllers/Admin/`), SignalR hub (`Realtime/`), JWT auth & `CurrentUserService` (`Authentication/`), Serilog & correlation (`Logging/`), `[Idempotent]` filter (`Idempotency/`), CORS (`Cors/`), and `GlobalExceptionHandler` (`Exceptions/`).
   - Realtime chat and notifications share a single server-push SignalR hub (`/hubs/realtime`, `RealtimeHub`) routing by authenticated user ID (`Clients.User` / `Clients.Users`) with in-process delivery (`DefaultHubLifetimeManager`, without a Redis backplane). Deploy a **single API instance** while using in-process SignalR; multi-instance scale-out requires adding a backplane (e.g. Redis) and cross-instance tests.
   - Controllers must **not** inject `AppDbContext` directly; all commands and queries dispatch through MediatR `ISender`.
