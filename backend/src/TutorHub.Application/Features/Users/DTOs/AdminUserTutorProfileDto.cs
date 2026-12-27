using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserTutorProfileDto(
    Guid Id,
    string Bio,
    string Education,
    int ExperienceYears,
    string? LatestApplicationStatus,
    decimal RatingAvg,
    int TotalReviews,
    decimal? WalletBalance,
    IReadOnlyList<AdminUserSubjectDto> Subjects,
    int TotalCompletedSessions
)
{
    public Guid? ApplicationId { get; init; }
    public int PublishedServices { get; init; }
    public int ActiveEnrollments { get; init; }
}
