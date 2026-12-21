using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetTutors;

public class GetTutorsQueryHandler : IRequestHandler<GetTutorsQuery, PagedResult<TutorSummaryDto>>
{
    private readonly IAppDbContext _context;

    private readonly IClock? _clock;

    public GetTutorsQueryHandler(IAppDbContext context, IClock? clock = null)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<PagedResult<TutorSummaryDto>> Handle(GetTutorsQuery request, CancellationToken cancellationToken)
    {
        var publicReviews = _context.Reviews.AsNoTracking().Where(r => !r.IsRemoved);
        // Marketplace visibility: Approved Application + Active User + At least one Published Service
        var query = _context.TutorProfiles
            .AsNoTracking()
            .Where(t => t.User.Status == AccountStatus.Active &&
                        t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved));

        // Filter by Minimum Rating
        if (request.MinRating.HasValue)
        {
            query = query.Where(t => (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m) >= request.MinRating.Value);
        }

        // Filter by Experience Range
        if (request.MinExperience.HasValue)
        {
            query = query.Where(t => t.ExperienceYears >= request.MinExperience.Value);
        }

        if (request.MaxExperience.HasValue)
        {
            query = query.Where(t => t.ExperienceYears <= request.MaxExperience.Value);
        }

        var today = DateOnly.FromDateTime(_clock?.UtcNow ?? DateTime.UtcNow);
        if (!string.IsNullOrWhiteSpace(request.DegreeLevel))
        {
            var pattern = VietnameseSearch.BuildContainsPattern(request.DegreeLevel);
            query = query.Where(t => t.Educations.Any(a =>
                a.Status == CredentialStatus.Approved && a.DegreeLevel != null &&
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.DegreeLevel)!.ToLower(), pattern, @"\")));
        }

        if (!string.IsNullOrWhiteSpace(request.University))
        {
            var pattern = VietnameseSearch.BuildContainsPattern(request.University);
            query = query.Where(t => t.Educations.Any(a =>
                a.Status == CredentialStatus.Approved && a.Institution != null &&
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.Institution)!.ToLower(), pattern, @"\")));
        }

        if (!string.IsNullOrWhiteSpace(request.Certification))
        {
            var pattern = VietnameseSearch.BuildContainsPattern(request.Certification);
            query = query.Where(t => t.Certifications.Any(a =>
                a.Status == CredentialStatus.Approved && (a.ExpiresAt == null || a.ExpiresAt >= today) && a.Title != null &&
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.Title)!.ToLower(), pattern, @"\")));
        }

        // All filters and tokens must match the same published service.
        var offers = _context.Services.AsNoTracking().Where(s => s.Status == ServiceStatus.Published);
        if (request.CategoryId.HasValue)
            offers = offers.Where(s => s.Subject.CategoryId == request.CategoryId);
        if (request.SubjectId.HasValue)
            offers = offers.Where(s => s.SubjectId == request.SubjectId);
        if (request.MinPrice.HasValue)
            offers = offers.Where(s => s.Price >= request.MinPrice);
        if (request.MaxPrice.HasValue)
            offers = offers.Where(s => s.Price <= request.MaxPrice);

        var term = VietnameseSearch.NormalizeTerm(request.Search);
        var tokens = VietnameseSearch.SearchTokens(term);
        var phrase = VietnameseSearch.BuildContainsPattern(term);
        // For a known subject, ignore incidental title/category matches such as "hoàn toàn".
        var subjectIds = term.Length == 0 ? Array.Empty<Guid>() : await _context.Subjects
            .Where(s => VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower() == term ||
                VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower().StartsWith(term + " "))
            .Select(s => s.Id).ToArrayAsync(cancellationToken);
        if (subjectIds.Length > 0)
        {
            offers = offers.Where(s => subjectIds.Contains(s.SubjectId) ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.TutorProfile.User.FullName)!.ToLower(), phrase, @"\"));
        }
        else
        {
            foreach (var token in tokens)
            {
                var pattern = VietnameseSearch.BuildContainsPattern(token);
                offers = offers.Where(s =>
                    EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.TutorProfile.User.FullName)!.ToLower(), pattern, @"\") ||
                    EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower(), pattern, @"\") ||
                    EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Name)!.ToLower(), pattern, @"\") ||
                    EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Category.Name)!.ToLower(), pattern, @"\"));
            }
        }

        query = query.Where(t => offers.Any(s => s.TutorProfileId == t.Id));
        var results = query.Select(t => new
        {
            Tutor = t,
            Price = offers.Where(s => s.TutorProfileId == t.Id).Min(s => s.Price),
            Rating = publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m,
            Reviews = publicReviews.Count(r => r.Enrollment.TutorProfileId == t.Id)
        });
        var totalCount = await results.CountAsync(cancellationToken);
        var ordered = request.SortBy?.ToLowerInvariant() switch
        {
            "price_asc" => results.OrderBy(x => x.Price),
            "price_desc" => results.OrderByDescending(x => x.Price),
            "reviews" => results.OrderByDescending(x => x.Reviews).ThenByDescending(x => x.Rating),
            "exp_desc" or "experience_desc" => results.OrderByDescending(x => x.Tutor.ExperienceYears).ThenByDescending(x => x.Rating),
            "rating_desc" => results.OrderByDescending(x => x.Rating).ThenByDescending(x => x.Reviews),
            _ when term.Length > 0 => results.OrderBy(x =>
                VietnameseSearch.UnaccentImmutable(x.Tutor.User.FullName)!.ToLower() == term ? 0 :
                subjectIds.Length > 0 && offers.Any(s => s.TutorProfileId == x.Tutor.Id && subjectIds.Contains(s.SubjectId)) ? 1 :
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(x.Tutor.User.FullName)!.ToLower(), phrase, @"\") ? 2 : 3)
                .ThenByDescending(x => x.Rating).ThenByDescending(x => x.Reviews),
            _ => results.OrderByDescending(x => x.Rating).ThenByDescending(x => x.Reviews)
        };

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 100 ? 100 : request.PageSize);

        var items = await ordered.ThenBy(x => x.Tutor.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new TutorSummaryDto(
                x.Tutor.Id,
                x.Tutor.UserId,
                x.Tutor.User.FullName,
                x.Tutor.User.AvatarUrl,
                x.Tutor.Bio,
                x.Tutor.Educations.Where(a => a.Status == CredentialStatus.Approved)
                    .OrderByDescending(a => a.ReviewedAt).ThenBy(a => a.Id).Select(a => a.Title).FirstOrDefault()
                    ?? (x.Tutor.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved && a.Education == x.Tutor.Education)
                        ? string.Empty : x.Tutor.Education),
                x.Tutor.ExperienceYears,
                x.Rating,
                x.Reviews,
                x.Tutor.Services.Where(s => s.Status == ServiceStatus.Published)
                    .Select(s => s.Subject.Name).ToList(),
                x.Price,
                x.Tutor.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                x.Tutor.Educations
                    .Where(a => a.Status == CredentialStatus.Approved)
                    .OrderByDescending(a => a.ReviewedAt).ThenBy(a => a.Id)
                    .Select(a => a.Institution)
                    .FirstOrDefault(),
                x.Tutor.Educations
                    .Where(a => a.Status == CredentialStatus.Approved)
                    .OrderByDescending(a => a.ReviewedAt).ThenBy(a => a.Id)
                    .Select(a => a.Major)
                    .FirstOrDefault(),
                x.Tutor.Educations
                    .Where(a => a.Status == CredentialStatus.Approved)
                    .OrderByDescending(a => a.ReviewedAt).ThenBy(a => a.Id)
                    .Select(a => a.DegreeLevel)
                    .FirstOrDefault(),
                x.Tutor.Certifications
                    .Where(a => a.Status == CredentialStatus.Approved && (a.ExpiresAt == null || a.ExpiresAt >= today))
                    .OrderByDescending(a => a.ReviewedAt).ThenBy(a => a.Id)
                    .Select(a => a.Title)
                    .FirstOrDefault(),
                x.Tutor.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.Achievements)
                    .FirstOrDefault()
            ))
            .ToListAsync(cancellationToken);

        items = items.Select(item => item with
        {
            RatingAvg = Math.Round(item.RatingAvg, 2),
            Subjects = item.Subjects.Distinct().ToList()
        }).ToList();

        return new PagedResult<TutorSummaryDto>(items, totalCount, pageNumber, pageSize);
    }
}
