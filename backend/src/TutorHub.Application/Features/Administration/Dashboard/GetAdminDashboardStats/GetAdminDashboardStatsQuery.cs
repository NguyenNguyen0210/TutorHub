using MediatR;
using TutorHub.Application.Features.Administration.Dashboard.DTOs;

namespace TutorHub.Application.Features.Administration.Dashboard.GetAdminDashboardStats;

public record GetAdminDashboardStatsQuery(DashboardPeriod Period = DashboardPeriod.All) : IRequest<AdminDashboardStatsDto>;
