# Database Design

[Docs Hub](../README.md) | [Architecture Overview](architecture.md)

TutorHub uses **PostgreSQL 16** managed via EF Core 10 migrations in `backend/src/TutorHub.Infrastructure/Persistence/Migrations/`.

## Core Entity Relationship Diagram

```mermaid
erDiagram
    Users ||--o| StudentProfiles : has
    Users ||--o| TutorProfiles : has
    Users ||--o| Wallets : owns
    Users ||--o{ TutorApplications : submits
    Users ||--o{ RefreshTokens : holds
    Users ||--o{ ExternalLogins : links

    Categories ||--o{ Subjects : contains
    TutorProfiles ||--o{ TutorSubjects : teaches
    Subjects ||--o{ TutorSubjects : mapped_to
    TutorProfiles ||--o{ Services : offers

    StudentProfiles ||--o{ Bookings : places
    Services ||--o{ Bookings : reserved_by
    Bookings ||--o| Enrollments : activates
    Bookings ||--o{ Transactions : records

    Enrollments ||--o{ Sessions : schedules
    Enrollments ||--o| Reviews : receives
    Sessions ||--o| LearningRecords : documents
    Sessions ||--o{ Disputes : contested_by
    Sessions ||--o{ Reminders : schedules

    Wallets ||--o{ WalletTransactions : ledger
    Wallets ||--o{ Withdrawals : requests
    Wallets ||--o{ TopUpRequests : credits
```

## Precision, Constraints & Integrity Guards

### Column Precision
* **Money amounts**: `numeric(12,2)` across wallets, bookings, enrollments, sessions, transactions, withdrawals, and top-ups.
* **Fee rates**: `numeric(5,4)` (e.g., `0.1000` snapshotted onto `Enrollment.PlatformFeeRate`).
* **Ratings** are derived from reviews.
* **JSONB**: `Service` stores `TagsJson`, `CurriculumJson`, `TargetAudienceJson`, `PrerequisitesJson`, and `FaqsJson` as PostgreSQL `jsonb`.

### Key Check Constraints
* `CK_Wallet_NonNegativeBalances`: `AvailableBalance >= 0`, `PendingBalance >= 0`, `WithdrawingBalance >= 0`.
* `CK_Withdrawal_PositiveAmount` & `CK_TopUpRequest_PositiveAmount`: `Amount > 0`.
* `CK_Session_Schedule`: `StartAt < EndAt`.
* `CK_Review_RatingRange`: `Rating BETWEEN 1 AND 5`.
* `CK_User_NonNegativeFailedLogins`: `AccessFailedCount >= 0`.

### Key Partial Unique Indexes
* `Reminders` allows one pending row per session and reminder type. A second partial index on `(DueAt, Id)` supports ordered scans of pending work.
* `Dispute`: At most 1 active dispute per `SessionId`; at most 1 financial resolution per `SessionId` where `AffectsFinancialResolution = TRUE`.
* `Transaction`: Unique `SessionId` where `Type = 'SessionPayoutCredit'`; unique `PaymentGatewayRef` where non-null.
* `TutorApplication`: At most one application in either `Pending` or `Approved` status per `UserId`.
* `Category` & `Subject`: Active category names are unique case-insensitively. Active subject names are unique case-insensitively within a category.
* `WishlistItem`: Unique `(UserId, TutorProfileId)` and `(UserId, ServiceId)` where non-null.

### Append-Only & Concurrency Protections
* PostgreSQL triggers protect audit logs and settled transactions. EF Core also enforces wallet ledger and top-up invariants. Direct SQL bypasses application checks.
* **Optimistic Concurrency**: PostgreSQL `xmin` (`xid`) on `Dispute`. `RevokedAt` concurrency token on `RefreshToken`.
* **Vietnamese Search**: `unaccent_immutable(text)` mapped via `VietnameseSearch.UnaccentImmutable` for `pg_trgm` GIN-indexed `LIKE` queries.

## Migration compatibility

Keep the ordered migrations. Both Compose stacks enable startup migration. An empty database and one upgraded from `20261106030616_AddServiceTrialVideoUrl` must converge. The model snapshot alone omits the `pg_trgm` and `unaccent` extensions, three functions, two integrity triggers, fourteen search indexes and three unique expression indexes. Data corrections such as status normalization and wallet backfill must run for existing installations.

Before changing the baseline, inventory deployed migration IDs and take a [restorable backup](../operations/backup-restore.md). Restore to an isolated database, apply pending migrations and compare schema-only dumps, extension and trigger definitions, data counts and financial balances with the candidate. Reproduce custom SQL explicitly and test both installation paths. Pause automatic migration during any approved cutover. Coordinate history mapping with every environment and retain the old application and backup for rollback. Never run a new initial migration over an existing schema.
