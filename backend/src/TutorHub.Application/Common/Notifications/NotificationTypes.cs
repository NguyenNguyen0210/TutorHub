namespace TutorHub.Application.Common.Notifications;

public static class NotificationTypes
{
    // 1. Marketplace
    public const string TutorApplicationSubmitted = "TutorApplicationSubmitted";
    public const string TutorApplicationApproved = "TutorApplicationApproved";
    public const string TutorApplicationRejected = "TutorApplicationRejected";

    // 2. Enrollment
    public const string PaymentSucceeded = "PaymentSucceeded";
    public const string EnrollmentActivated = "EnrollmentActivated";
    public const string EnrollmentCancelled = "EnrollmentCancelled";

    // 3. Sessions & Attendance
    public const string SessionScheduled = "SessionScheduled";
    public const string SessionRescheduled = "SessionRescheduled";
    public const string SessionCancelled = "SessionCancelled";
    public const string SessionReminderDue = "SessionReminderDue";
    public const string GracePeriodStarted = "GracePeriodStarted";
    public const string GracePeriodClosingSoon = "GracePeriodClosingSoon";
    public const string SessionCompleted = "SessionCompleted";

    // 4. Financial & Payouts
    public const string EarningCreated = "EarningCreated";
    public const string RefundCreated = "RefundCreated";
    public const string RefundCompleted = "RefundCompleted";
    public const string RefundFailed = "RefundFailed";
    public const string WithdrawalRequested = "WithdrawalRequested";
    public const string WithdrawalCompleted = "WithdrawalCompleted";
    public const string WithdrawalFailed = "WithdrawalFailed";

    // 5. Trust, Safety & Disputes
    public const string ReviewCreated = "ReviewCreated";
    public const string DisputeCreated = "DisputeCreated";
    public const string DisputeResolved = "DisputeResolved";
    public const string ReportCreated = "ReportCreated";
    public const string ReportResolved = "ReportResolved";

    // 6. Student Wallet & Top-up
    public const string StudentTopUpConfirmed = "StudentTopUpConfirmed";
    public const string StudentTopUpRejected = "StudentTopUpRejected";
    public const string StudentWithdrawalCompleted = "StudentWithdrawalCompleted";
    public const string StudentWithdrawalFailed = "StudentWithdrawalFailed";
}
