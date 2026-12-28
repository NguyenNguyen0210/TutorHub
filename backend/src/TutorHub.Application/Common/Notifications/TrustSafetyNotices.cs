using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record ReviewCreatedNotice(
    Guid ReviewId,
    Guid EnrollmentId,
    Guid TutorId,
    Guid TutorUserId,
    Guid StudentUserId,
    int Rating) : Notice(NotificationTypes.ReviewCreated)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => $"/tutors/{TutorId}#danh-gia";
}

public sealed record DisputeCreatedNotice(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid RaisedByUserId,
    Guid TargetUserId) : Notice(NotificationTypes.DisputeCreated)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => DisputeLink(role, DisputeId);
}

public sealed record DisputeResolvedNotice(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Resolution) : Notice(NotificationTypes.DisputeResolved)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => DisputeLink(role, DisputeId);
}

public sealed record ReportCreatedNotice(
    Guid ReportId,
    Guid ReporterUserId,
    Guid TargetUserId,
    string Reason) : Notice(NotificationTypes.ReportCreated)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => string.Empty;
}

public sealed record ReportResolvedNotice(
    Guid ReportId,
    Guid ReportedUserId,
    Guid ReporterUserId,
    string Decision,
    string Resolution) : Notice(NotificationTypes.ReportResolved)
{
    // Only the reporter may open the private report.
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        ReporterUserId == recipientId ? $"/app/reports?reportId={ReportId}" : string.Empty;
}
