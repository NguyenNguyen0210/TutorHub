using MediatR;
using TutorHub.Application.Features.Reports.DTOs;

namespace TutorHub.Application.Features.Reports.GetAdminReportById;

public record GetAdminReportByIdQuery(
    Guid Id
) : IRequest<AdminReportDetailDto>;
