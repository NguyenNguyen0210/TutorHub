namespace TutorHub.Api.Contracts.Reviews;

public record ReportReviewRequest(
    string Description,
    string? EvidenceUrl = null
);
