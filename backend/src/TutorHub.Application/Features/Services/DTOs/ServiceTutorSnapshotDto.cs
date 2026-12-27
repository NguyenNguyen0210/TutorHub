namespace TutorHub.Application.Features.Services.DTOs;

public record ServiceTutorSnapshotDto(
    Guid TutorProfileId,
    Guid UserId,
    string FullName,
    string? AvatarUrl,
    string? Bio,
    string? Education,
    int ExperienceYears,
    decimal RatingAvg,
    int TotalReviews,
    int TotalStudents,
    bool IsVerified
);
