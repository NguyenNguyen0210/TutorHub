using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Tutors.DTOs;

public record TutorProfileDto(
    Guid Id,
    Guid UserId,
    string FullName,
    string? AvatarUrl,
    string Bio,
    string Education,
    int ExperienceYears,
    decimal RatingAvg,
    int TotalReviews,
    List<TutorSubjectDto> Subjects,
    List<ServiceSummaryDto> Services,
    bool IsVerified = true,
    List<TutorCredentialDto>? Credentials = null,
    List<int>? RatingDistribution = null,
    List<Resume.ExperienceDto>? Experiences = null
);
