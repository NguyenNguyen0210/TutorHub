# ADR-0004: PostgreSQL Concurrency Controls

- **Status:** Accepted
- **Context:** Concurrent booking creation, session scheduling/cancellation, wallet escrow transfers, dispute resolution, and auto-payouts can cause race conditions or negative balances.
- **Decision:** Use `ITransactionLock` in `TutorHub.Application.Abstractions.Concurrency`, implemented by `PostgresTransactionLock` / `PostgresAdvisoryLock` in `TutorHub.Infrastructure.Persistence.Concurrency`. Critical mutations acquire deterministic transaction-scoped advisory locks (`pg_advisory_xact_lock(hashtextextended(...))`, sorted in `AcquireManyAsync` to prevent deadlocks) and row-level `SELECT ... FOR UPDATE` locks, guarded by an active-transaction check (`CurrentTransaction is not null`) so locks are never acquired in autocommit mode, and backed by PostgreSQL `CHECK` constraints, partial unique indexes, and `xmin` optimistic concurrency tokens.
- **Consequences:**
  - Application handlers stay decoupled from PostgreSQL SQL specifics while preserving exact lock ordering and transaction lifetimes (still requiring callers to follow the same lock order and avoid long-running transactions while holding locks).
  - Unit tests can use `NoOpTransactionLock.Instance` without relational database dependencies, while integration tests verify real PostgreSQL concurrency (`xmin` reduces claim races without guaranteeing exactly-once execution after lease expiry).
