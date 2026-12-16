# Domain Glossary

[Docs Hub](../README.md)

Shared business and technical terms used across **TutorHub** code, database schemas, and documentation.

| Term | Definition |
| --- | --- |
| **Booking** | Commercial purchase order created when a student reserves a tutor's `Service`. Holds for **15 minutes** (`HoldingExpiresAt`) before expiring unless paid (`Paid`) or cancelled (`Cancelled`). |
| **Enrollment** | Active learning contract created once a `Booking` is paid. Snapshots `TotalPrice`, `TotalSessions`, `SessionDurationMinutes`, and `PlatformFeeRate` (`0.10` by default) immutably. |
| **Session** | An individual lesson (`SessionNumber` `1..N`) inside an `Enrollment`, allocated an immutable `SessionPrice` by `EnrollmentSessionAllocator`. Lifecycle: `Unscheduled` -> `Scheduled` -> `AwaitingPayout` -> `Completed` / `Cancelled`. |
| **Grace Period** | The **12-hour** post-lesson review window (`AwaitingPayout`) triggered after `Session.EndAt` passes. Allows the student to report an issue (`HasIssueReport = true`) or open a `Dispute` before `AutoPayoutJob` releases funds. |
| **Unified Wallet** | Single 3-bucket `Wallet` per `User` (used by both Students and Tutors) tracking `AvailableBalance`, `PendingBalance` (escrow), and `WithdrawingBalance`. |
| **Platform Fee** | Commission split from gross session payout via `PlatformFeeCalculator.SplitGross(gross, rate)` using `MidpointRounding.AwayFromZero` to `numeric(12,2)`. |
| **Dispute** | Formal conflict raised on a `Session` (`Open` -> `UnderReview` / `RequiresAdminFinancialIntervention` / `RequiresAdminRefundSettlement` -> `Resolved` / `Dismissed`). `DisputeFinancialCalculator` enforces `StudentRefund + TutorGrossRelease == grossAmount`. |
| **Learning Record** | Write-once summary note (`<= 2000` chars) submitted by a tutor for a `Session` (`1:0..1`). |
| **Outbox Message** | Transactional event row (`OutboxMessages`) persisted atomically with business state changes and dispatched asynchronously by `OutboxDispatcherJob` to `BusinessEventNotificationHandler`. |
| **Idempotency Key** | Client-supplied `Idempotency-Key` header hashed with method, path, user ID, and body (`DbIdempotencyStore`) to guarantee safe retries on financial/booking mutations. |
| **TokenVersion** | Integer counter on `User` incremented on `Suspend()` / `Ban()` to immediately invalidate active JWTs and SignalR connections (`ActiveAccountHubFilter`). |
