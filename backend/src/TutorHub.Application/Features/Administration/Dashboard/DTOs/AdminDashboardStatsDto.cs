namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record AdminDashboardStatsDto(
    UserStatsDto Users,
    TutorStatsDto Tutors,
    BookingStatsDto Bookings,
    FinancialStatsDto Financials,
    ActionQueueDto ActionQueue,
    DateTime UpdatedAt = default,
    DateTime? FromUtc = null,
    string Period = "All"
);
