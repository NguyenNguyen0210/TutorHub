using FluentValidation;

namespace TutorHub.Application.Features.Administration.Dashboard.GetAdminDashboardStats;

public class GetAdminDashboardStatsQueryValidator : AbstractValidator<GetAdminDashboardStatsQuery>
{
    public GetAdminDashboardStatsQueryValidator()
    {
        RuleFor(query => query.Period).IsInEnum();
    }
}
