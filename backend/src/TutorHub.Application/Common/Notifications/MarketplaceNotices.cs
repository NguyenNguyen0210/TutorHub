namespace TutorHub.Application.Common.Notifications;

public sealed record TutorApplicationSubmittedNotice(
    Guid ApplicationId,
    Guid TutorUserId) : Notice(NotificationTypes.TutorApplicationSubmitted);

public sealed record TutorApplicationApprovedNotice(
    Guid ApplicationId,
    Guid TutorUserId,
    Guid AdminId) : Notice(NotificationTypes.TutorApplicationApproved);

public sealed record TutorApplicationRejectedNotice(
    Guid ApplicationId,
    Guid TutorUserId,
    string Reason) : Notice(NotificationTypes.TutorApplicationRejected);
