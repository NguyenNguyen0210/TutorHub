namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record UserStatsDto(
    int TotalUsers,
    int TotalStudents,
    int TotalTutors,
    int ActiveUsers
);
