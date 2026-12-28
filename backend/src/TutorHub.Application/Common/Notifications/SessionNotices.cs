using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record SessionScheduledNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime StartAt,
    DateTime EndAt) : Notice(NotificationTypes.SessionScheduled)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record SessionRescheduledNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime PreviousStartAt,
    DateTime PreviousEndAt,
    DateTime NewStartAt,
    DateTime NewEndAt,
    Guid? RescheduleRequestId = null,
    Guid? AcceptedByUserId = null) : Notice(NotificationTypes.SessionRescheduled)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record SessionCancelledNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Reason) : Notice(NotificationTypes.SessionCancelled)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record SessionReminderDueNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime StartAt) : Notice(NotificationTypes.SessionReminderDue)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record GracePeriodClosingSoonNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    int SessionNumber,
    DateTime GracePeriodEndsAt) : Notice(NotificationTypes.GracePeriodClosingSoon)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record GracePeriodStartedNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime GracePeriodEndsAt) : Notice(NotificationTypes.GracePeriodStarted)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record SessionCompletedNotice(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    MoneyDto EarningAmount) : Notice(NotificationTypes.SessionCompleted)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}
