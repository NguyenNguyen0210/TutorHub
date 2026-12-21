using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.GetServiceDetail;

public class GetServiceDetailQueryHandler(IAppDbContext db) : IRequestHandler<GetServiceDetailQuery, ServiceDetailDto>
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<ServiceDetailDto> Handle(GetServiceDetailQuery request, CancellationToken cancellationToken)
    {
        var visibleReviews = db.Reviews.AsNoTracking().Where(r => !r.IsRemoved);
        var detail = await db.Services.AsNoTracking()
            .Where(s => s.Id == request.Id)
            .Select(s => new
            {
                Service = s,
                Tutor = s.TutorProfile,
                TutorName = s.TutorProfile.User.FullName,
                s.TutorProfile.User.AvatarUrl,
                TutorStatus = s.TutorProfile.User.Status,
                IsApproved = s.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                SubjectName = s.Subject.Name,
                s.Subject.CategoryId,
                CategoryName = s.Subject.Category.Name,
                TutorRatingSum = visibleReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId)
                    .Sum(r => (int?)r.Rating) ?? 0,
                TutorReviewCount = visibleReviews.Count(r => r.Enrollment.TutorProfileId == s.TutorProfileId),
                EnrolledCount = db.Enrollments.Count(e => e.ServiceId == s.Id),
                CompletedCount = db.Enrollments.Count(e => e.ServiceId == s.Id && e.Status == EnrollmentStatus.Completed),
                StudentsTaught = db.Enrollments.Where(e => e.TutorProfileId == s.TutorProfileId)
                    .Select(e => e.StudentProfileId).Distinct().Count()
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Service", request.Id);

        var service = detail.Service;
        var isOwner = request.CurrentUserId == detail.Tutor.UserId;
        if (!isOwner && (service.Status != ServiceStatus.Published ||
            detail.TutorStatus != AccountStatus.Active || !detail.IsApproved))
        {
            throw new NotFoundException("Service", request.Id);
        }

        var tutorRating = detail.TutorReviewCount == 0
            ? 0m
            : Math.Round((decimal)detail.TutorRatingSum / detail.TutorReviewCount, 2);
        var reviewsQuery = visibleReviews.Where(r => r.Enrollment.ServiceId == service.Id);

        var recentReviewsList = await reviewsQuery
            .OrderByDescending(r => r.CreatedAt)
            .Take(5)
            .Select(r => new ServiceReviewItemDto(
                r.Id,
                r.Enrollment.StudentProfile.User.FullName,
                r.Enrollment.StudentProfile.User.AvatarUrl,
                r.Rating,
                r.Comment,
                r.CreatedAt,
                r.TutorReply,
                r.TutorRepliedAt
            ))
            .ToListAsync(cancellationToken);

        var ratings = await reviewsQuery.Select(r => r.Rating).ToListAsync(cancellationToken);

        var curriculum = ParseCurriculum(service);
        var targetAudience = ParseStringList(service.TargetAudienceJson) ?? new List<string>();
        var prerequisites = ParseStringList(service.PrerequisitesJson) ?? new List<string>();
        var faqs = ParseFaqs(service.FaqsJson) ?? new List<FaqItemDto>();

        decimal pricePerSession = service.TotalSessions > 0
            ? Math.Round(service.Price / service.TotalSessions, 0)
            : service.Price;

        double satisfactionRate = ratings.Count == 0 ? 0 : Math.Round(100.0 * ratings.Count(r => r >= 4) / ratings.Count, 1);

        var tutorSnapshot = new ServiceTutorSnapshotDto(
            service.TutorProfileId,
            detail.Tutor.UserId,
            detail.TutorName,
            detail.AvatarUrl,
            detail.Tutor.Bio,
            detail.Tutor.Education,
            detail.Tutor.ExperienceYears,
            tutorRating,
            detail.TutorReviewCount,
            detail.StudentsTaught,
            detail.IsApproved
        );

        var subjectSnapshot = new ServiceSubjectDto(
            service.SubjectId,
            detail.SubjectName,
            detail.CategoryId,
            detail.CategoryName
        );

        var metrics = new ServiceMetricsDto(
            detail.EnrolledCount,
            detail.CompletedCount,
            satisfactionRate
        );

        return new ServiceDetailDto(
            service.Id,
            service.Title,
            service.Description,
            service.CoverImageUrl,
            service.TrialLessonUrl,
            service.TrialVideoUrl,
            service.LearningScope,
            service.ExpectedOutcome,
            targetAudience,
            prerequisites,
            service.TotalSessions,
            service.SessionDurationMinutes,
            service.Price,
            pricePerSession,
            service.Status.ToString(),
            service.CreatedAt,
            subjectSnapshot,
            tutorSnapshot,
            curriculum,
            faqs,
            metrics,
            recentReviewsList,
            ratings.Count == 0 ? 0 : Math.Round((decimal)ratings.Average(), 2),
            ratings.Count,
            Enumerable.Range(1, 5).Select(star => ratings.Count(r => r == star)).ToList()
        );
    }

    private static List<CurriculumItemDto> ParseCurriculum(Domain.Entities.Service service)
    {
        if (!string.IsNullOrWhiteSpace(service.CurriculumJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<CurriculumItemDto>>(service.CurriculumJson, JsonOptions);
                if (parsed != null && parsed.Count > 0)
                {
                    return parsed;
                }
            }
            catch
            {
                // Fallback on json error
            }
        }

        return new List<CurriculumItemDto>();
    }

    private static List<string>? ParseStringList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static List<FaqItemDto>? ParseFaqs(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<FaqItemDto>>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
