using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record PaymentSucceededNotice(
    Guid BookingId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid EnrollmentId) : Notice(NotificationTypes.PaymentSucceeded)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => EnrollmentLink(role, EnrollmentId);
}

public sealed record EnrollmentActivatedNotice(
    Guid EnrollmentId,
    Guid StudentId,
    Guid TutorId,
    Guid StudentUserId,
    Guid TutorUserId) : Notice(NotificationTypes.EnrollmentActivated)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => EnrollmentLink(role, EnrollmentId);
}

public sealed record EnrollmentCancelledNotice(
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    Guid CancelledByUserId,
    string Reason) : Notice(NotificationTypes.EnrollmentCancelled)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => EnrollmentLink(role, EnrollmentId);
}
