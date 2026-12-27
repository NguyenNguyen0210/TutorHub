namespace TutorHub.Application.Features.Services.DTOs;

public record ServiceDetailDto(
    Guid Id,
    string Title,
    string Description,
    string? CoverImageUrl,
    string? TrialLessonUrl,
    string? TrialVideoUrl,
    string? LearningScope,
    string? ExpectedOutcome,
    List<string> TargetAudience,
    List<string> Prerequisites,
    int TotalSessions,
    int SessionDurationMinutes,
    decimal Price,
    decimal PricePerSession,
    string Status,
    DateTime CreatedAt,
    ServiceSubjectDto Subject,
    ServiceTutorSnapshotDto Tutor,
    List<CurriculumItemDto> Curriculum,
    List<FaqItemDto> Faqs,
    ServiceMetricsDto Metrics,
    List<ServiceReviewItemDto> RecentReviews,
    decimal RatingAvg = 0,
    int TotalReviews = 0,
    List<int>? RatingDistribution = null
);
