using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DirectNotificationsAndSessionReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Stop writes and drain immediate work with the previous release before upgrading.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT FROM "EmailDeliveries" WHERE "Status" IN ('Pending', 'Processing'))
                        OR EXISTS (SELECT FROM "OutboxMessages" WHERE "Status" IN ('Pending', 'Processing')
                            AND "EventType" NOT IN ('SessionReminderDue', 'GracePeriodClosingSoon')) THEN
                        RAISE EXCEPTION 'Drain pending email and immediate outbox work before upgrading TutorHub';
                    END IF;
                END $$;
                """);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextReminderAt",
                table: "Sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                -- Use the current session deadlines. A retry timestamp can differ from the intended reminder.
                WITH reminders AS (
                    SELECT "AggregateId", "EventType",
                        CASE WHEN "Payload" IS JSON OBJECT THEN lower("Payload")::jsonb->>'startat' END AS start_at
                    FROM "OutboxMessages"
                    WHERE "Status" IN ('Pending', 'Processing')
                      AND "EventType" IN ('SessionReminderDue', 'GracePeriodClosingSoon')
                )
                UPDATE "Sessions" s SET "NextReminderAt" = CASE s."Status"
                    WHEN 'Scheduled' THEN s."StartAt" - interval '24 hours'
                    WHEN 'AwaitingPayout' THEN s."GracePeriodEndsAt" - interval '2 hours'
                END
                FROM reminders o
                WHERE o."AggregateId" = s."Id"
                  AND ((o."EventType" = 'SessionReminderDue' AND s."Status" = 'Scheduled' AND s."StartAt" > now()
                        -- JSON can carry one digit more precision than PostgreSQL timestamps.
                        AND CASE WHEN pg_input_is_valid(o.start_at, 'timestamptz') THEN
                            abs(extract(epoch FROM o.start_at::timestamptz - s."StartAt")) <= 0.000001 ELSE false END)
                    OR (o."EventType" = 'GracePeriodClosingSoon' AND s."Status" = 'AwaitingPayout'
                        AND s."GracePeriodEndsAt" > now() AND NOT s."HasIssueReport"
                        AND NOT s."IsPayoutReleased" AND s."PayoutBlockedReason" IS NULL));

                -- Materialize links formerly resolved by GetNotificationQuery. Ignore malformed old payloads.
                WITH original AS (
                    SELECT n."Id", n."UserId", n."Type", n."DeepLink", u."Role",
                        CASE WHEN u."Role" = 'Student' THEN '/student' ELSE '/tutor' END AS workspace,
                        CASE WHEN o."Payload" IS JSON OBJECT THEN lower(o."Payload")::jsonb END AS data
                    FROM "Notifications" n
                    JOIN "Users" u ON u."Id" = n."UserId"
                    JOIN "OutboxMessages" o ON o."EventId" = n."EventId" AND o."EventType" = n."Type"
                ), targets AS (
                    SELECT original.*,
                        coalesce(b."Id"::text, data->>'bookingid') AS booking,
                        CASE WHEN b."Id" IS NOT NULL THEN e."Id"::text
                             ELSE nullif(data->>'enrollmentid', '00000000-0000-0000-0000-000000000000') END AS enrollment,
                        data->>'sessionid' AS session_id, data->>'withdrawalid' AS withdrawal,
                        data->>'topuprequestid' AS topup, data->>'disputeid' AS dispute
                    FROM original
                    LEFT JOIN "Transactions" t ON original."Type" IN ('RefundCreated','RefundCompleted','RefundFailed')
                        AND t."Id"::text = data->>'transactionid'
                    LEFT JOIN "StudentProfiles" sp ON sp."UserId" = original."UserId"
                    LEFT JOIN "Bookings" b ON b."Id" = t."BookingId" AND b."StudentProfileId" = sp."Id"
                    LEFT JOIN "Enrollments" e ON e."BookingId" = b."Id"
                ), links AS (
                    SELECT "Id", CASE
                        WHEN "Type" IN ('RefundCreated','RefundCompleted','RefundFailed') AND enrollment IS NULL
                            THEN '/student/wallet?tab=payments&bookingId=' || booking
                        WHEN "Type" IN ('PaymentSucceeded','EnrollmentActivated','EnrollmentCancelled',
                                        'RefundCreated','RefundCompleted','RefundFailed')
                            THEN workspace || '/enrollments/' || enrollment
                        WHEN "Type" IN ('SessionScheduled','SessionRescheduled','SessionCancelled','SessionReminderDue',
                                        'GracePeriodStarted','GracePeriodClosingSoon','SessionIssueReported','SessionCompleted','EarningCreated')
                            THEN workspace || '/sessions/' || session_id
                        WHEN "Type" = 'StudentWalletPaymentSucceeded' AND "Role" = 'Student'
                            THEN '/student/wallet?tab=payments&bookingId=' || booking
                        WHEN "Type" = 'StudentTopUpRequested' AND "Role" = 'Admin'
                            THEN '/admin/student-wallets?tab=topups&recordId=' || topup
                        WHEN "Type" IN ('StudentTopUpConfirmed','StudentTopUpRejected') AND "Role" = 'Student'
                            THEN '/student/wallet?tab=topups&recordId=' || topup
                        WHEN "Type" = 'StudentWithdrawalRequested' AND "Role" = 'Admin'
                            THEN '/admin/student-wallets?tab=withdrawals&recordId=' || withdrawal
                        WHEN "Type" IN ('StudentWithdrawalCompleted','StudentWithdrawalFailed') AND "Role" = 'Student'
                            THEN '/student/wallet?tab=withdrawals&recordId=' || withdrawal
                        WHEN "Type" IN ('WithdrawalRequested','WithdrawalCompleted','WithdrawalFailed')
                            THEN workspace || '/wallet?tab=withdrawals&recordId=' || withdrawal
                        WHEN "Type" = 'TutorApplicationSubmitted' AND "Role" = 'Admin'
                            THEN '/admin/tutor-applications?applicationId=' || (data->>'applicationid')
                        WHEN "Type" IN ('DisputeCreated','DisputeResolved')
                            THEN (CASE WHEN "Role" = 'Admin' THEN '/admin/' ELSE '/app/' END) || 'disputes/' || dispute
                        WHEN "Type" = 'ReviewCreated'
                            THEN '/tutors/' || coalesce(data->>'tutorprofileid', data->>'tutorid') || '#danh-gia'
                    END AS link FROM targets
                )
                UPDATE "Notifications" n SET "DeepLink" = links.link
                FROM links WHERE links."Id" = n."Id" AND links.link IS NOT NULL AND links.link IS DISTINCT FROM n."DeepLink";
                """);

            // Retain historical rows for reconciliation. No runtime code reads these tables.
            migrationBuilder.RenameTable(name: "EmailDeliveries", newName: "LegacyEmailDeliveries");
            migrationBuilder.RenameTable(name: "OutboxMessages", newName: "LegacyOutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_NextReminderAt",
                table: "Sessions",
                column: "NextReminderAt",
                filter: "\"NextReminderAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Sessions_NextReminderAt",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "NextReminderAt",
                table: "Sessions");

            migrationBuilder.RenameTable(name: "LegacyEmailDeliveries", newName: "EmailDeliveries");
            migrationBuilder.RenameTable(name: "LegacyOutboxMessages", newName: "OutboxMessages");
        }
    }
}
