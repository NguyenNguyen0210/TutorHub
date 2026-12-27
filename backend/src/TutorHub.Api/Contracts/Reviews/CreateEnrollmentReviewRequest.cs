namespace TutorHub.Api.Contracts.Reviews;

public record CreateEnrollmentReviewRequest(
    int Rating,
    string? Comment = null
);
