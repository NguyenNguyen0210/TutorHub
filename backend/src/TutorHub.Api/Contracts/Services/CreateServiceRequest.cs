using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Api.Contracts.Services;

public record CreateServiceRequest(
    Guid SubjectId,
    string Title,
    string Description,
    string? ShortDescription,
    string[]? Tags,
    string? LearningScope,
    string? ExpectedOutcome,
    int TotalSessions,
    int SessionDurationMinutes,
    decimal Price,
    string? TrialLessonUrl,
    string? TrialVideoUrl,
    string? CoverImageUrl,
    List<CurriculumItemInput>? Curriculum = null,
    List<string>? TargetAudience = null,
    List<string>? Prerequisites = null,
    List<FaqInput>? Faqs = null
);
