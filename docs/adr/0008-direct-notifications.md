# ADR-0008 Direct notification delivery and session reminders

Accepted on 2026-12-17. Supersedes [ADR-0005](0005-outbox-pattern.md).

## Decision

TutorHub keeps MediatR for commands and queries. A single scoped `NotificationService` handles
notification creation and delivery. The service shares the handler's database context.

1. The handler calls `CreateAsync` or `CreateActivationAsync`. The service adds in-app notifications
   to the context and returns the messages for eligible recipients. It keeps no pending messages.
2. The handler saves the business change, ledger entries and notifications together. If it opened
   a transaction, it commits the transaction before continuing.
3. The handler passes the returned messages to `SendAsync`. The service applies channel policy,
   renders the templates and calls `IRealtimeNotifier` and `IEmailSender`.

Registration and password changes use `SendAccountEmailAsync` after saving.
The password reset OTP flow keeps its own short retries.

Each SignalR push and SMTP send has a five-second cancellation timeout. A failed send is logged with
the notification ID, channel and error type. The next recipient can still receive their notification.
There is no delivery queue, automatic replay or delivery history for these attempts. A process crash
or request cancellation after commit can lose an email. Requests take longer when SMTP is slow.
The in-app notification remains available. Never repeat a payment to recover a missed email.

## Notifications in the current handlers

- Booking payments, including wallet payments, produce `PaymentSucceeded` for the student and `EnrollmentActivated` for the tutor.
- Reporting an issue creates a dispute and sends one `DisputeCreated` notification to each participant.
- A withdrawal request sends `WithdrawalRequested` to the requester. The student's wallet link opens the corresponding withdrawal.
- No handler currently sends a separate admin alert for a new student top-up or withdrawal. Admins can review the records in the wallet console.

The requirements catalog also lists `StudentWalletPaymentSucceeded`, `SessionIssueReported`, `StudentTopUpRequested` and `StudentWithdrawalRequested`. These have no separate send path. Existing notification rows keep their original type, text and link. The frontend still recognizes all four types.

## Links and unread counts

`NotificationService.ResolveDeepLink` builds the final link for each recipient before saving the notification. A report link goes only to its reporter. The frontend checks the destination and translates links in older records. Each target still enforces access independently.

The notification page and workspace badge share one TanStack Query count per user. Marking notifications as read updates the cached pages and count after a successful response, then refreshes active queries. SignalR (`/hubs/realtime`) refreshes notifications and the chat inbox separately, and reconnecting refreshes both. The notification page and workspace badges disable periodic polling while `/hubs/realtime` is connected and fall back to polling every 60 seconds when disconnected.

## Scheduled reminders

`ReminderSchedulingService` writes to `Reminders` in the session transaction. One row represents a
scheduled time for all eligible recipients. Scheduling more than 24 hours ahead creates a class
reminder for both participants, due 24 hours before class. Rescheduling cancels the pending reminder
and applies the same rule to the new time. Entering the 12-hour grace period schedules a reminder
for the student two hours before expiry. Cancellation, an issue report, payout or a payout block
cancels pending reminders. Historical rows keep their final status.

`SessionReminderJob` scans each minute and drains due rows in pages of 100 with up to four independent
scopes at a time. Each transaction locks the session row (`FOR UPDATE`), which all reminder writers share
as their coordination point, then re-reads the reminder by ID, session, `Pending` status, due time, and
current schedule. It skips stale reminders and expires those past their deadline.
The worker commits the in-app notifications and the `Processed` status together, then awaits SignalR
and email delivery. A failed transaction leaves work pending until a later scan. Processed records
confirm in-app creation only. The direct delivery policy above still applies.

See the [upgrade procedure](../operations/runbook.md#2-upgrading-to-direct-notifications) before deploying.
