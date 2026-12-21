using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.GetPublicServices;

public class GetPublicServicesQueryHandler : IRequestHandler<GetPublicServicesQuery, PagedResult<PublicServiceListItemDto>>
{
    private readonly IAppDbContext _context;

    public GetPublicServicesQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<PublicServiceListItemDto>> Handle(GetPublicServicesQuery request, CancellationToken cancellationToken)
    {
        var publicReviews = _context.Reviews.AsNoTracking().Where(r => !r.IsRemoved);
        // Public visibility: Published status + Active Tutor Account + Approved Tutor Application
        var query = _context.Services
            .AsNoTracking()
            .Where(s => s.Status == ServiceStatus.Published &&
                        s.TutorProfile.User.Status == AccountStatus.Active &&
                        s.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved));

        // Filter by Category
        if (request.CategoryId.HasValue)
        {
            query = query.Where(s => s.Subject.CategoryId == request.CategoryId.Value);
        }

        // Filter by Subject
        if (request.SubjectId.HasValue)
        {
            query = query.Where(s => s.SubjectId == request.SubjectId.Value);
        }

        // Filter by Price Range
        if (request.MinPrice.HasValue)
        {
            query = query.Where(s => s.Price >= request.MinPrice.Value);
        }

        if (request.MaxPrice.HasValue)
        {
            query = query.Where(s => s.Price <= request.MaxPrice.Value);
        }

        // Filter by Tutor's Minimum Rating
        if (request.MinRating.HasValue)
        {
            query = query.Where(s => (publicReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId).Average(r => (decimal?)r.Rating) ?? 0m) >= request.MinRating.Value);
        }

        var term = VietnameseSearch.NormalizeTerm(request.Search);
        foreach (var token in VietnameseSearch.SearchTokens(term))
        {
            var pattern = VietnameseSearch.BuildContainsPattern(token);
            query = query.Where(s =>
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Description)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Name)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Category.Name)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.TutorProfile.User.FullName)!.ToLower(), pattern, @"\"));
        }

        var phrase = VietnameseSearch.BuildContainsPattern(term);
        var prefix = VietnameseSearch.EscapeLikePattern(term) + "%";
        query = request.SortBy?.ToLower() switch
        {
            "price_asc" => query.OrderBy(s => s.Price).ThenBy(s => s.Id),
            "price_desc" => query.OrderByDescending(s => s.Price).ThenBy(s => s.Id),
            "rating_desc" => query.OrderByDescending(s => (publicReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId).Average(r => (decimal?)r.Rating) ?? 0m))
                                  .ThenByDescending(s => publicReviews.Count(r => r.Enrollment.TutorProfileId == s.TutorProfileId))
                                  .ThenBy(s => s.Id),
            "newest" => query.OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id),
            "sessions_desc" => query.OrderByDescending(s => s.TotalSessions).ThenBy(s => s.Id),
            _ when term.Length > 0 => query.OrderBy(s =>
                VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower() == term ? 0 :
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower(), prefix, @"\") ? 1 :
                VietnameseSearch.UnaccentImmutable(s.Subject.Name)!.ToLower() == term ? 2 :
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower(), phrase, @"\") ? 3 :
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Name)!.ToLower(), phrase, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.TutorProfile.User.FullName)!.ToLower(), phrase, @"\") ? 4 :
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Description)!.ToLower(), phrase, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Category.Name)!.ToLower(), phrase, @"\") ? 5 : 6)
                .ThenByDescending(s => publicReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId).Average(r => (decimal?)r.Rating) ?? 0m)
                .ThenByDescending(s => publicReviews.Count(r => r.Enrollment.TutorProfileId == s.TutorProfileId))
                .ThenBy(s => s.Id),
            _ => query.OrderByDescending(s => (publicReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId).Average(r => (decimal?)r.Rating) ?? 0m))
                      .ThenByDescending(s => publicReviews.Count(r => r.Enrollment.TutorProfileId == s.TutorProfileId))
                      .ThenByDescending(s => s.CreatedAt)
                      .ThenBy(s => s.Id)
        };

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 12 : (request.PageSize > 100 ? 100 : request.PageSize);

        var projectedQuery = query.Select(s => new PublicServiceListItemDto(
            s.Id,
            s.Title,
            s.Description,
            s.LearningScope,
            s.ExpectedOutcome,
            s.SubjectId,
            s.Subject.Name,
            s.Subject.CategoryId,
            s.Subject.Category.Name,
            s.TotalSessions,
            s.SessionDurationMinutes,
            s.Price,
            !string.IsNullOrWhiteSpace(s.TrialVideoUrl) || !string.IsNullOrWhiteSpace(s.TrialLessonUrl),
            s.TutorProfileId,
            s.TutorProfile.UserId,
            s.TutorProfile.User.FullName,
            s.TutorProfile.User.AvatarUrl,
            (publicReviews.Where(r => r.Enrollment.TutorProfileId == s.TutorProfileId).Average(r => (decimal?)r.Rating) ?? 0m),
            publicReviews.Count(r => r.Enrollment.TutorProfileId == s.TutorProfileId),
            _context.Enrollments.Count(e => e.ServiceId == s.Id),
            s.CreatedAt
        ));

        var page = await PagedResult<PublicServiceListItemDto>.CreateAsync(
            projectedQuery,
            pageNumber,
            pageSize,
            cancellationToken);

        var roundedItems = page.Items
            .Select(item => item with { TutorRating = Math.Round(item.TutorRating, 2) })
            .ToList();

        return new PagedResult<PublicServiceListItemDto>(roundedItems, page.TotalCount, page.PageNumber, page.PageSize);
    }
}
