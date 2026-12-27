# ADR-0001: Clean Architecture

- **Status:** Accepted
- **Context:** TutorHub handles marketplace discovery, scheduling, escrow wallets, payouts, disputes, and third-party integrations (PostgreSQL, Redis, S3-compatible object storage, VNPay, MailKit, Google OAuth).
- **Decision:** Separate the backend into four projects (`TutorHub.Domain`, `TutorHub.Application`, `TutorHub.Infrastructure`, `TutorHub.Api`) with inward-pointing dependencies verified by `TutorHub.ArchitectureTests`.
- **Consequences:**
  - Business entities and domain calculators (`PlatformFeeCalculator`, `EnrollmentSessionAllocator`, `DisputeFinancialCalculator`, `SessionSchedulingRules`) have zero external NuGet or framework dependencies.
  - External adapters (VNPay, Object Storage, MailKit, Redis, Postgres) are swappable behind `TutorHub.Application.Abstractions.*` interfaces.
