# Operations Runbook

[Docs Hub](../README.md) | [Monitoring](monitoring.md) | [Backup & Restore](backup-restore.md)

## 1. `/health/ready` Returns `503 Service Unavailable`
* **Symptom**: Readiness probe fails on `database` or `redis`.
* **Checks**:
  1. Inspect container status: `docker compose ps` (or `docker compose -f docker-compose.prod.yml ps`).
  2. Check API logs for `CorrelationId` / connection errors: `docker logs tutorhub-api --tail 200`.
  3. Verify PostgreSQL (`pg_isready`) and Redis (`redis-cli ping`).
* **Resolution**: Restart the unhealthy dependency; `ConnectionMultiplexer` uses `AbortOnConnectFail=false` and reconnects automatically once Redis recovers.

## 2. Outbox Messages Stuck or `DeadLettered`
* **Context**: `OutboxDispatcherJob` retries up to 5 times with exponential backoff (up to 300s) before marking `OutboxMessage.Status = DeadLettered`.
* **Investigation**:
  1. Query dead-lettered rows:
     ```sql
     SELECT "Id", "EventType", "RetryCount", "LastError", "CreatedAt"
     FROM "OutboxMessages"
     WHERE "Status" = 'DeadLettered'
     ORDER BY "CreatedAt" DESC;
     ```
  2. Fix the root cause (e.g., transient dependency or bad payload) and reset `Status = 'Pending'`, `RetryCount = 0`, `NextAttemptAt = NULL` to reprocess.

## 3. `AutoPayoutJob` Quarantined Sessions
* **Context**: If a tutor's `Wallet.PendingBalance < SessionPrice` during auto-payout, `SessionPayoutService` (invoked by `AutoPayoutJob`) atomically sets `Session.PayoutBlockedReason` and records a `SESSION_PAYOUT_BLOCKED` `AuditLog` entry inside the same transaction (before mutating any wallet balance) so the session stops spinning without faking a student `HasIssueReport`.
* **Investigation & Recovery**:
  1. Query blocked sessions:
     ```sql
     SELECT "Id", "EnrollmentId", "SessionNumber", "SessionPrice", "PayoutBlockedReason", "UpdatedAt"
     FROM "Sessions"
     WHERE "PayoutBlockedReason" IS NOT NULL AND "IsPayoutReleased" = false;
     ```
  2. Inspect `"AuditLogs"` (`Action = 'SESSION_PAYOUT_BLOCKED'`), `"WalletTransactions"`, and `"Transactions"` for that `EnrollmentId`/`TutorProfileId` and reconcile the tutor's escrow balance.
  3. Once reconciled, call `POST /api/v1/admin/sessions/{id}/unblock-payout` with a reconciliation reason (writes `SESSION_PAYOUT_UNBLOCKED` audit log and clears `PayoutBlockedReason`); the next `AutoPayoutJob` tick releases the payout automatically.

## 4. Email Delivery Failures (`EmailDeliveries`)
* **Context**: `EmailDeliveryJob` retries SMTP failures up to 5 times before setting `Status = 'Failed'`.
* **Checks**:
  1. Verify `Smtp__Host`, `Smtp__Port`, `Smtp__UseSsl`, and Resend API key (`Smtp__Password`).
  2. Check Resend dashboard for domain verification (`tutorhub.id.vn`) or rate limits.

## 5. VNPay IPN Mismatch / Late Webhook
* **Context**: VNPay callbacks are verified by HMAC-SHA512 in `VnPayPaymentGateway`. If a booking expired (`HoldingExpired`) before IPN arrival, `Booking.ReactivateForPayment` handles late payment activation or logs a warning if already settled/cancelled.
* **Checks**: Filter logs by `HandlePaymentWebhookCommandHandler` and the `vnp_TxnRef` / `CorrelationId`.
