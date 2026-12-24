# Operations Runbook

[Docs Hub](../README.md) | [Monitoring](monitoring.md) | [Backup & Restore](backup-restore.md)

## 1. Readiness reports a dependency failure
* **Symptom**: `/health/ready` returns HTTP 503 if PostgreSQL fails or HTTP 200 with `Degraded` if only Redis fails. Inspect `checks` for both statuses.
* **Checks**:
  1. Inspect container status: `docker compose ps` (or `docker compose -f docker-compose.prod.yml ps`).
  2. Check API logs for `CorrelationId` / connection errors: `docker logs tutorhub-api --tail 200`.
  3. Verify PostgreSQL (`pg_isready`) and Redis (`redis-cli ping`).
* **Resolution**: Restart the unhealthy dependency; `ConnectionMultiplexer` uses `AbortOnConnectFail=false` and reconnects automatically once Redis recovers.

## 2. Upgrading to direct notifications

1. Back up the database. Pause incoming writes and allow the old workers to finish immediate work.
   Inspect failed emails and dead letters separately. Stop all old API instances before migration.
2. Check the two counts below on the old schema. Both must be zero. If work remains, drain it
   with the previous release. The migration stops on pending or processing immediate work.

   ```sql
   SELECT count(*) FROM "EmailDeliveries" WHERE "Status" IN ('Pending', 'Processing');
   SELECT count(*) FROM "OutboxMessages" WHERE "Status" IN ('Pending', 'Processing')
     AND "EventType" NOT IN ('SessionReminderDue', 'GracePeriodClosingSoon');
   ```

3. Apply `DirectNotificationsAndSessionReminders`. It transfers eligible reminders, fixes historical
   links and retains `LegacyOutboxMessages` and `LegacyEmailDeliveries` for reconciliation.
   These tables can contain personal data. Restrict access and follow the existing retention policy.
4. Start the new release and verify in-app notifications and due session reminders. Avoid mixed
   versions. After new writes, rolling back the schema alone cannot reconstruct the old queues.
   Reconcile changes with the backup before reverting to the previous application.

### Moving existing session deadlines to Reminders

For installations already on `DirectNotificationsAndSessionReminders`, back up the database and stop
all writers and workers before applying `CreateSessionReminders`. The migration copies eligible
`Sessions.NextReminderAt` values, including overdue reminders still within their window, before
dropping the column. Null deadlines stay unscheduled. Check pending rows by type and due time
before restarting the updated API. Do not run older binaries against the new schema.
The down migration restores the pending deadline for each current session stage. Preserve a backup
if you need the reminder history after rollback.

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

## 4. Email or reminder missing

* Check whether the notification exists for the intended account. Check the delivery policy,
  SMTP configuration and logs for its notification ID. The handler attempts delivery after commit.
  There is no background retry for notification emails. Never replay a payment to resend email.
* For a reminder, inspect `Reminders` by `SessionId`, `Type`, `DueAt`, `Status` and `ProcessedAt`.
  Check the session status, class start, grace deadline, payout block and disputes. A failed
  transaction leaves the reminder pending for a later scan. An SMTP failure after commit leaves
  the in-app notification intact. Check channel logs before investigating missing deliveries.

## 5. VNPay IPN Mismatch / Late Webhook
* **Context**: VNPay callbacks are verified by HMAC-SHA512 in `VnPayPaymentGateway`. If a booking expired (`HoldingExpired`) before IPN arrival, `Booking.ReactivateForPayment` handles late payment activation or logs a warning if already settled/cancelled.
* **Checks**: Filter logs by `HandlePaymentWebhookCommandHandler` and the `vnp_TxnRef` / `CorrelationId`.
