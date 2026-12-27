using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Reports;

public record ResolveReportRequest(
    ReportDecision Decision,
    string Resolution
);
