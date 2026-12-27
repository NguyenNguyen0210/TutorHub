namespace TutorHub.Api.Contracts.Users;

public record ReportUserRequest(
    string Reason,
    string? EvidenceUrl = null
);
