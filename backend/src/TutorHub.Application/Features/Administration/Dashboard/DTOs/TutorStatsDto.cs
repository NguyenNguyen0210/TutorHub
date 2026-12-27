namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record TutorStatsDto(
    int VerifiedTutors,
    int PendingReviewTutors,
    int DraftTutors,
    int RejectedTutors,
    int SuspendedTutors
);
