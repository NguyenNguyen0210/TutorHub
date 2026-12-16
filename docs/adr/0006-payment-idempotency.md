# ADR-0006: Payment and Mutation Idempotency

- **Status:** Accepted (Simplified — KISS & YAGNI)
- **Context:** Network retries or duplicate client submissions on bookings, VNPay/wallet payments, withdrawals, top-ups, and admin financial resolutions risk double-charging or duplicate mutations. Because 6 of the 8 idempotent handlers manage their own PostgreSQL transactions and row/advisory locks, sharing a single outer transaction from the HTTP filter would require invasive refactoring across core financial handlers.
- **Decision:**
  1. Protect mutating endpoints with `[Idempotent]` / `[Idempotent(RequireKey = true)]` (`TutorHub.Api.Idempotency`). `RequestFingerprintHelper` computes a single SHA-256 hash over `Method | NormalizedPath | CanonicalQuery | UserId | CanonicalJsonBody`.
  2. Use a strict **one-way state machine** in `DbIdempotencyStore`:
     - `Not Exists -> Processing -> Completed | Failed`
     - Backed by PostgreSQL Unique Index `IX_IdempotencyRecords_Key_UserId` on `(Key, UserId)` with `NULLS NOT DISTINCT` (`.AreNullsDistinct(false)`).
     - Catch `DbUpdateException` **only** when `PostgresException.SqlState == "23505"` and `ConstraintName == "IX_IdempotencyRecords_Key_UserId"`; let all other DB errors propagate.
     - `SaveCompletedAsync` and `ReleaseFailedAsync` use `ExecuteUpdateAsync` with `WHERE Status == Processing`, bypassing the shared `ChangeTracker` so failing handlers never accidentally commit dirty entities.
  3. **No automatic takeover / blind retry**:
     - `Processing` always returns `409 Conflict` (`InFlight`) — no timeout takeover, no fencing tokens, no heartbeats.
     - `Failed` returns `409 Conflict` (`Failed`) — callers must verify the outcome and use a new `Idempotency-Key` to retry, avoiding blind re-execution of ambiguous post-commit failures.
  4. **Safe Retention Cleanup**: `IdempotencyCleanupJob` purges **only** expired `Completed` records (`Status == Completed && ExpiresAt <= now`) in batches of 5,000; unresolved `Processing`/`Failed` records are never auto-deleted.
  5. **Stable Frontend Keys**: Financial UI forms (`TutorWithdraw`, `StudentWalletWithdraw`, `BookingCheckout`, `StudentWalletTopUp`, `CheckoutTopUpDialog`, `WithdrawalReviewDrawer`, `StudentWalletAdjustment`) bind one UUID per payload fingerprint in a ref so retries reuse the same key while modified inputs generate a fresh key.
- **Consequences & Trade-offs:**
  - **Guarantees**: Prevents concurrent duplicate execution (`23505` unique index), replays cached `Completed` responses (`Idempotency-Replay: true`), blocks payload/endpoint reuse (`422`), and isolates keys per user.
  - **Accepted Limitation (Crash Window)**: If the process crashes in the narrow window between business transaction commit and `SaveCompletedAsync`, the record remains `Processing` and rejects retries with `409` until manually inspected, rather than risking duplicate financial execution.
  - **Testing**: Verified directly against real PostgreSQL in `DbIdempotencyStoreIntegrationTests` (no production `InMemoryDatabase` fallback branches).
