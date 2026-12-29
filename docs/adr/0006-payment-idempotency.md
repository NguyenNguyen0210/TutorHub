# ADR-0006: HTTP Idempotency-Key Layer (Retired)

- **Status:** Retired
- **Context:** Earlier revisions added a PostgreSQL-backed HTTP `Idempotency-Key` filter (`[Idempotent]`, `DbIdempotencyStore`, `IdempotencyRecords`, `GET /api/v1/idempotency/outcome`, `IdempotencyCleanupJob`) and a client-side `sessionStorage` reconciliation runner (`financialRecovery.js`). In practice this added substantial operational, cognitive, and frontend recovery complexity on top of domain state-machine and database constraint protections.
- **Decision:**
  - Retire the entire HTTP `Idempotency-Key` subsystem (filter, store, reconciliation endpoint, cleanup worker, frontend recovery wrapper) and drop the `IdempotencyRecords` table via a forward EF Core migration (`DropIdempotencyRecords`), while preserving all historical applied migrations.
  - Rely on natural domain/database idempotency and PostgreSQL constraints ([ADR-0004](0004-postgresql-concurrency.md)):
    - **VNPay IPN webhooks:** captured gateway reference check + unique indexes (`IX_Enrollments_BookingId`, `IX_Transactions_PaymentGatewayRef`).
    - **AutoPayout:** `IsPayoutReleased` guard + `IX_Transactions_SessionId`.
    - **Booking creation (RM13):** active `Holding` reuse per `(StudentProfileId, ServiceId)`.
    - **State-machine financial transitions (`PayFromWallet`, `CompleteWithdrawal`, `ResolveDispute`, `AdjustWallet`):** terminal-status checks (`409 Conflict` on repeated transitions), `ExpectedAvailableBalance` optimistic guard on manual adjustments, optimistic concurrency tokens (`Withdrawal.Status`, `Dispute` `xmin`), and UI in-flight submission locks to prevent double-clicks.
- **Consequences:**
  - Much simpler API contract, frontend forms, and maintenance footprint (no required `Idempotency-Key` header, no `sessionStorage` recovery dialogs, one fewer background worker).
  - Operations without a natural key (`CreateWithdrawal`, `CreateVnPayTopUp`, `CreateVnPayPaymentUrl`, `AdjustWallet`) no longer automatically replay cached HTTP responses across ambiguous network timeouts; users and admins should verify wallet/transaction history before retrying after a lost connection.
