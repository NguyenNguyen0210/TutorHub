namespace TutorHub.Api.Contracts.Reports;

public record CreateReportRequest(
    string Description,
    string? EvidenceUrl = null
);
