namespace TutorHub.Application.Common.Notifications;

public sealed record ReviewCreatedNotice(
    Guid ReviewId,
    Guid EnrollmentId,
    Guid TutorId,
    Guid TutorUserId,
    Guid StudentUserId,
    int Rating) : Notice(NotificationTypes.ReviewCreated);

public sealed record DisputeCreatedNotice(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid RaisedByUserId,
    Guid TargetUserId) : Notice(NotificationTypes.DisputeCreated);

public sealed record DisputeResolvedNotice(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Resolution) : Notice(NotificationTypes.DisputeResolved);

public sealed record ReportCreatedNotice(
    Guid ReportId,
    Guid ReporterUserId,
    Guid TargetUserId,
    string Reason) : Notice(NotificationTypes.ReportCreated);

public sealed record ReportResolvedNotice(
    Guid ReportId,
    Guid ReportedUserId,
    Guid ReporterUserId,
    string Decision,
    string Resolution) : Notice(NotificationTypes.ReportResolved);
