# ADR-0005: Transactional Outbox Pattern

- Superseded by [ADR-0008](0008-direct-notifications.md). The following describes the previous implementation.
- **Context:** Business state changes (bookings, payments, enrollments, sessions, disputes, payouts) must reliably emit notifications and emails without losing events or publishing events for rolled-back transactions.
- **Decision:** Persist `OutboxMessage` records in `AppDbContext` within the same database transaction as the business mutation (`OutboxExtensions.AddOutboxMessage`). `OutboxDispatcherJob` polls pending messages using `xmin` optimistic worker leases, exponential idle backoff, and retry/dead-letter handling, dispatching `IBusinessEvent` notifications through MediatR `IPublisher` to `BusinessEventNotificationHandler`.
- **Consequences:**
  - Guarantees at-least-once event delivery atomically with business state commits.
  - Supports delayed scheduled reminders (`NextAttemptAt`) and cancellation (`CancelPendingOutboxMessagesAsync`) when state transitions invalidate pending reminders.
