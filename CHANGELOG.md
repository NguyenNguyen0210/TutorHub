# Changelog

All notable changes to **TutorHub** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Fixed

- Compute enrollment totals from released gross payouts and settled tuition refunds. Exclude refunds for excess payment attempts, including older bank settlements identified by audit records.
- Refresh enrollment and session details after cancellation, isolate late responses across routes and reject unverifiable wallet history before retry.
- Require transaction locks in production handlers and classify PostgreSQL conflicts by SQL state and constraint name.

### Build

- Target .NET 10, EF Core 10, Node.js 24 and Vite 7. Preserve PostgreSQL migration history and database integrity triggers.

### Added
- **Documentation Suite**: Reorganized repository and `docs/` under Docs-as-Code structure (`requirements/`, `design/`, `adr/`, `development/`, `operations/`, `user/`), added `LICENSE` (MIT), `CONTRIBUTING.md`, `SECURITY.md`, `database-design.md`, `threat-model.md`, `glossary.md`, `monitoring.md`, `runbook.md`, `backup-restore.md`, `coding-standards.md`, `git-workflow.md`, `user-guide.md`, and `faq.md`.
- **Architecture Enforcement**: Added `TutorHub.ArchitectureTests` (`DependencyRulesTests`) to enforce Clean Architecture layer boundaries and prevent controllers from injecting `AppDbContext` directly.
- **Structured Logging Upgrade**: Added two-stage Serilog bootstrap logger in `Program.cs`, dynamic HTTP request logging (`RequestLoggingExtensions`, 1,000 ms slow-request threshold), MediatR `LoggingBehavior<,>` (`UseCase` scope, PII-safe), and 4xx `Warning` vs 5xx `Error` classification in `GlobalExceptionHandler`.
- **Central Package Management**: Added `backend/Directory.Packages.props` managing all NuGet versions across `backend/src/*` and `backend/tests/*`.

### Changed
- **Repository Layout**: Consolidated backend source and tests into `backend/{src,tests}` and moved frontend to `frontend/`, placing `Directory.Build.props` at the shared `backend/` root.
- **Backend Organization**: Grouped `TutorHub.Api` and `TutorHub.Infrastructure` by capability; unified `TutorHub.Application` features by business capability (consolidating `Admin/*` and `Services/*` slices, separating `TutorApplications/`); extracted `ITransactionLock` from `PostgresAdvisoryLock`; moved SignalR hubs/services and `CurrentUserService` to `TutorHub.Api`.
- **Frontend Architecture**: Refactored `frontend/src/` from type/role folders into feature-based modules (`app/`, `features/`, `shared/`).
- **Logging Pipeline Order**: Moved `CorrelationIdMiddleware` ahead of `UseExceptionHandler()` so unhandled exceptions retain `CorrelationId` in `LogContext`.

### Removed
- Removed stale `PROJECT_TREE.md` snapshot from repository root.

## [0.1.0] - 2026-11-06

### Added
- Core tutoring marketplace: discovery, tutor onboarding & approval, service packages (with cover images & MP4 demo videos), wishlist, and reviews.
- Booking & financial lifecycle: 15-minute booking holds, VNPay 2.1.0 integration, unified 3-bucket wallets (`Available`, `Pending`, `Withdrawing`), withdrawals, student top-ups, and automated 12-hour post-lesson grace period payout (`AutoPayoutJob`).
- Dispute & trust/safety workflows: evidence uploads, participant responses, pro-rata financial resolution, and append-only `AuditLogs` / `WalletTransactions` / `Transactions`.
- Real-time messaging & notifications via SignalR (`/hubs/chat`, `/hubs/notifications`) backed by Redis, transactional `OutboxMessages`, and MailKit SMTP email delivery.
