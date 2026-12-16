using MediatR;
using TutorHub.Application.Features.Reports.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Reports.ResolveReport;

public record ResolveReportCommand(
    Guid Id,
    ReportDecision Decision,
    string Resolution
) : IRequest<AdminReportDetailDto>;
