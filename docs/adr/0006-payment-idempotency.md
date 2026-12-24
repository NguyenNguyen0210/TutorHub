# ADR-0006: Payment and Mutation Idempotency

- **Status:** Accepted (Simplified — KISS & YAGNI)
- **Context:** Network retries or duplicate client submissions on bookings, VNPay/wallet payments, withdrawals, top-ups, and admin financial resolutions risk double-charging or duplicate mutations. Because several idempotent handlers manage their own PostgreSQL transactions and row locks, sharing a single outer transaction from the HTTP filter would require invasive refactoring across core financial handlers.
- **Decision:**
  1. Protect mutating endpoints with `[Idempotent]` (key required, including booking creation) (`TutorHub.Api.Idempotency`). `RequestFingerprintHelper` computes a single SHA-256 hash over `Method | NormalizedPath | CanonicalQuery | UserId | CanonicalJsonBody`.
  2. Use a strict **one-way state machine** in `DbIdempotencyStore`:
     - `Not Exists -> Processing -> Completed | Failed`
     - Backed by PostgreSQL Unique Index `IX_IdempotencyRecords_Key_UserId` on `(Key, UserId)` with `NULLS NOT DISTINCT` (`.AreNullsDistinct(false)`).
     - Catch `DbUpdateException` **only** when `PostgresException.SqlState == "23505"` and `ConstraintName == "IX_IdempotencyRecords_Key_UserId"`; let all other DB errors propagate.
     - `SaveCompletedAsync` and `ReleaseFailedAsync` use `ExecuteUpdateAsync` with `WHERE Status == Processing`, bypassing the shared `ChangeTracker` so failing handlers never accidentally commit dirty entities.
  3. **No automatic takeover / blind retry**:
     - `Processing` always returns `409 Conflict` (`InFlight`) — no timeout takeover, no fencing tokens, no heartbeats.
     - `Failed` returns `409 Conflict` (`Failed`) — callers must verify the outcome and use a new `Idempotency-Key` to retry, avoiding blind re-execution of ambiguous post-commit failures.
  4. **Atomic result**. The store tracks the acquired row in the handler's scoped DbContext. Each protected handler sets `ResultId` before saving its business changes. One transaction persists both. A non-empty ID identifies the booking, withdrawal, wallet ledger entry, dispute, top-up or payment transaction. A null ID identifies a legacy row. A new row starts with the empty UUID. EF includes the original `Processing` status in the update predicate so a late write after a terminal failure rolls back.
  5. **Reconciliation**. `GET /api/v1/idempotency/outcome` looks up the authenticated account, key and exact original endpoint. A committed ID takes precedence over filter status. Only a new-format empty receipt with a terminal failure or a completed 4xx rejection authorizes a confirmed restart. A missing or legacy record is inconclusive. An unfinished request without a receipt stays blocked even after expiry.
  6. **Retention**. The replay window is 24 hours, or one hour for both VNPay URL operations. After expiry the cleanup job removes completed response bodies in batches of 5,000. It retains new receipts and deletes expired completed legacy rows. Processing and failed records remain available for investigation.
  7. **Frontend**. Before sending, save a UUID, endpoint and SHA-256 of recursively sorted JSON in `sessionStorage` per user and operation. Preserve array order. After an ambiguous failure or same-tab reload use the stored key for a read-only check. Never infer success or failure from the browser clock, balance or history. A confirmed restart requires explicit consent. A retrieved VNPay URL only initializes payment. IPN settlement remains independent.
- **Consequences**
  - A crash after commit can leave a request marked Processing. Its receipt still identifies the original operation without another POST.
  - Keys with retained receipts cannot be reused after expiry. Storage grows with the number of operations. Cross-tab coordination and recovery after clearing browser storage are outside this design.
  - Run the database migration before rolling out the new API. Old code cannot supply a receipt. Do not backfill legacy failures with empty UUIDs.
