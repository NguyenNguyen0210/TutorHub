using TutorHub.Application.Common.Events;

namespace TutorHub.Application.Common.Notifications;

public static class NotificationDeliveryPolicy
{
    private static readonly HashSet<string> EmailEnabledTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        // 1. Marketplace & Tutor Applications
        BusinessEventTypes.TutorApplicationSubmitted,
        BusinessEventTypes.TutorApplicationApproved,
        BusinessEventTypes.TutorApplicationRejected,

        // 2. Enrollment & Payments
        BusinessEventTypes.PaymentSucceeded,
        BusinessEventTypes.EnrollmentActivated,
        BusinessEventTypes.EnrollmentCancelled,

        // 3. Sessions & Grace Period
        BusinessEventTypes.SessionScheduled,
        BusinessEventTypes.SessionRescheduled,
        BusinessEventTypes.SessionCancelled,
        BusinessEventTypes.GracePeriodStarted,
        BusinessEventTypes.SessionIssueReported,
        BusinessEventTypes.SessionCompleted,
        BusinessEventTypes.SessionReminderDue,
        BusinessEventTypes.GracePeriodClosingSoon,
        "SessionReminder",
        "GracePeriodReminder",

        // 4. Financial, Payouts & Student Wallet
        BusinessEventTypes.EarningCreated,
        BusinessEventTypes.RefundCreated,
        BusinessEventTypes.RefundCompleted,
        BusinessEventTypes.RefundFailed,
        BusinessEventTypes.WithdrawalRequested,
        BusinessEventTypes.WithdrawalCompleted,
        BusinessEventTypes.WithdrawalFailed,
        BusinessEventTypes.StudentTopUpConfirmed,
        BusinessEventTypes.StudentTopUpRejected,
        BusinessEventTypes.StudentWithdrawalCompleted,
        BusinessEventTypes.StudentWithdrawalFailed,

        // 5. Trust, Reviews & Disputes
        BusinessEventTypes.ReviewCreated,
        BusinessEventTypes.DisputeCreated,
        BusinessEventTypes.DisputeResolved,
        BusinessEventTypes.ReportCreated,
        BusinessEventTypes.ReportResolved,

        // 6. Security, Identity & Authentication
        "AccountVerification",
        "PasswordChanged"
    };

    private static readonly HashSet<string> CriticalTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        BusinessEventTypes.PaymentSucceeded,
        BusinessEventTypes.EnrollmentActivated,
        BusinessEventTypes.EnrollmentCancelled,
        BusinessEventTypes.SessionCancelled,
        BusinessEventTypes.SessionIssueReported,
        BusinessEventTypes.RefundCreated,
        BusinessEventTypes.RefundCompleted,
        BusinessEventTypes.RefundFailed,
        BusinessEventTypes.WithdrawalRequested,
        BusinessEventTypes.WithdrawalCompleted,
        BusinessEventTypes.WithdrawalFailed,
        BusinessEventTypes.StudentTopUpConfirmed,
        BusinessEventTypes.StudentTopUpRejected,
        BusinessEventTypes.StudentWithdrawalCompleted,
        BusinessEventTypes.StudentWithdrawalFailed,
        BusinessEventTypes.DisputeCreated,
        BusinessEventTypes.DisputeResolved,
        "AccountVerification",
        "PasswordChanged"
    };

    public static bool ShouldSendEmail(string notificationType)
        => EmailEnabledTypes.Contains(notificationType);

    public static bool IsCriticalNotification(string notificationType)
        => CriticalTypes.Contains(notificationType);
}
