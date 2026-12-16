using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings.DTOs;

public static class SessionMapper
{
    public static SessionDto ToDto(Session session)
    {
        return new SessionDto(
            Id: session.Id,
            EnrollmentId: session.EnrollmentId,
            SessionNumber: session.SessionNumber,
            SessionPrice: session.SessionPrice,
            StartAt: session.StartAt,
            EndAt: session.EndAt,
            Status: session.Status,
            IsPayoutReleased: session.IsPayoutReleased,
            CreatedAt: session.CreatedAt,
            CompletedAt: session.CompletedAt,
            CancelledAt: session.CancelledAt,
            GracePeriodStartedAt: session.GracePeriodStartedAt,
            GracePeriodEndsAt: session.GracePeriodEndsAt,
            HasIssueReport: session.HasIssueReport,
            IssueReportReason: session.IssueReportReason,
            IssueReportedAt: session.IssueReportedAt,
            TutorName: session.Enrollment?.TutorProfile?.User?.FullName,
            SubjectName: session.Enrollment?.Subject?.Name,
            CancellationReason: session.Status == SessionStatus.Cancelled && session.ResolutionSource == "SingleSessionCancel"
                ? session.ResolutionNotes : null,
            PayoutBlockedReason: session.PayoutBlockedReason
        );
    }

    public static List<SessionDto> ToOrderedList(IEnumerable<Session> sessions)
    {
        return sessions
            .OrderBy(s => s.SessionNumber)
            .Select(ToDto)
            .ToList();
    }
}
