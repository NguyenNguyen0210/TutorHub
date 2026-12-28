using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record TutorApplicationSubmittedNotice(
    Guid ApplicationId,
    Guid TutorUserId) : Notice(NotificationTypes.TutorApplicationSubmitted)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        $"/admin/tutor-applications?applicationId={ApplicationId}";
}

public sealed record TutorApplicationApprovedNotice(
    Guid ApplicationId,
    Guid TutorUserId,
    Guid AdminId) : Notice(NotificationTypes.TutorApplicationApproved)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => "/tutor/profile";
}

public sealed record TutorApplicationRejectedNotice(
    Guid ApplicationId,
    Guid TutorUserId,
    string Reason) : Notice(NotificationTypes.TutorApplicationRejected)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => "/tutor/application";
}
