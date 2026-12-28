using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public abstract record Notice(string EventType)
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;

    public abstract string ResolveDeepLink(UserRole role, Guid recipientId);

    protected static string WorkspaceOf(UserRole role) => role == UserRole.Student ? "student" : "tutor";
    protected static string EnrollmentLink(UserRole role, Guid enrollmentId) => $"/{WorkspaceOf(role)}/enrollments/{enrollmentId}";
    protected static string SessionLink(UserRole role, Guid sessionId) => $"/{WorkspaceOf(role)}/sessions/{sessionId}";
    protected static string WithdrawalLink(UserRole role, Guid withdrawalId) => $"/{WorkspaceOf(role)}/wallet?tab=withdrawals&recordId={withdrawalId}";
    protected static string DisputeLink(UserRole role, Guid disputeId) => role == UserRole.Admin ? $"/admin/disputes/{disputeId}" : $"/app/disputes/{disputeId}";
    protected static string RefundLink(UserRole role, Guid enrollmentId, Guid? bookingId) =>
        enrollmentId == Guid.Empty && bookingId.HasValue
            ? $"/student/wallet?tab=payments&bookingId={bookingId}"
            : EnrollmentLink(role, enrollmentId);
}
