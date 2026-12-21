namespace TutorHub.Application.Common.Notifications;

public static class NotificationDeliveryPolicy
{
    private static readonly HashSet<string> EmailEnabledTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        // 1. Marketplace & Tutor Applications
        NotificationTypes.TutorApplicationSubmitted,
        NotificationTypes.TutorApplicationApproved,
        NotificationTypes.TutorApplicationRejected,

        // 2. Enrollment & Payments
        NotificationTypes.PaymentSucceeded,
        NotificationTypes.EnrollmentActivated,
        NotificationTypes.EnrollmentCancelled,

        // 3. Sessions & Grace Period
        NotificationTypes.SessionScheduled,
        NotificationTypes.SessionRescheduled,
        NotificationTypes.SessionCancelled,
        NotificationTypes.GracePeriodStarted,
        NotificationTypes.SessionCompleted,
        NotificationTypes.SessionReminderDue,
        NotificationTypes.GracePeriodClosingSoon,
        "SessionReminder",
        "GracePeriodReminder",

        // 4. Financial, Payouts & Student Wallet
        NotificationTypes.EarningCreated,
        NotificationTypes.RefundCreated,
        NotificationTypes.RefundCompleted,
        NotificationTypes.RefundFailed,
        NotificationTypes.WithdrawalRequested,
        NotificationTypes.WithdrawalCompleted,
        NotificationTypes.WithdrawalFailed,
        NotificationTypes.StudentTopUpConfirmed,
        NotificationTypes.StudentTopUpRejected,
        NotificationTypes.StudentWithdrawalCompleted,
        NotificationTypes.StudentWithdrawalFailed,

        // 5. Trust, Reviews & Disputes
        NotificationTypes.ReviewCreated,
        NotificationTypes.DisputeCreated,
        NotificationTypes.DisputeResolved,
        NotificationTypes.ReportCreated,
        NotificationTypes.ReportResolved,

        // 6. Security, Identity & Authentication
        "AccountVerification",
        "PasswordChanged"
    };

    private static readonly HashSet<string> CriticalTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        NotificationTypes.PaymentSucceeded,
        NotificationTypes.EnrollmentActivated,
        NotificationTypes.EnrollmentCancelled,
        NotificationTypes.SessionCancelled,
        NotificationTypes.RefundCreated,
        NotificationTypes.RefundCompleted,
        NotificationTypes.RefundFailed,
        NotificationTypes.WithdrawalRequested,
        NotificationTypes.WithdrawalCompleted,
        NotificationTypes.WithdrawalFailed,
        NotificationTypes.StudentTopUpConfirmed,
        NotificationTypes.StudentTopUpRejected,
        NotificationTypes.StudentWithdrawalCompleted,
        NotificationTypes.StudentWithdrawalFailed,
        NotificationTypes.DisputeCreated,
        NotificationTypes.DisputeResolved,
        "AccountVerification",
        "PasswordChanged"
    };

    public static bool ShouldSendEmail(string notificationType)
        => EmailEnabledTypes.Contains(notificationType);

    public static bool IsCriticalNotification(string notificationType)
        => CriticalTypes.Contains(notificationType);
}
