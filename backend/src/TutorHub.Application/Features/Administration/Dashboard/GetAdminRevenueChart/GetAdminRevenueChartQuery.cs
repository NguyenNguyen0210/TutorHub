using MediatR;
using TutorHub.Application.Features.Administration.Dashboard.DTOs;

namespace TutorHub.Application.Features.Administration.Dashboard.GetAdminRevenueChart;

public record GetAdminRevenueChartQuery(
    int Months = 6
) : IRequest<RevenueChartDto>;
