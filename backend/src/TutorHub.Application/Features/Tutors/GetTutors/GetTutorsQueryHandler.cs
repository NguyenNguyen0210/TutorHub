using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetTutors;

public class GetTutorsQueryHandler : IRequestHandler<GetTutorsQuery, PagedResult<TutorSummaryDto>>
{
    private readonly IAppDbContext _context;

    public GetTutorsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<TutorSummaryDto>> Handle(GetTutorsQuery request, CancellationToken cancellationToken)
    {
        var publicReviews = _context.Reviews.AsNoTracking().Where(r => !r.IsRemoved);
        // Marketplace visibility: Approved Application + Active User + At least one Published Service
        var query = _context.TutorProfiles
            .AsNoTracking()
            .Include(t => t.User)
            .Include(t => t.TutorSubjects)
                .ThenInclude(ts => ts.Subject)
                    .ThenInclude(s => s.Category)
            .Include(t => t.Services)
            .Where(t => t.User.Status == AccountStatus.Active &&
                        t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved) &&
                        t.Services.Any(s => s.Status == ServiceStatus.Published));

        // Filter by Category
        if (request.CategoryId.HasValue)
        {
            query = query.Where(t =>
                t.Services.Any(s => s.Status == ServiceStatus.Published && s.Subject.CategoryId == request.CategoryId.Value) ||
                t.TutorSubjects.Any(ts => ts.IsActive && ts.Subject.CategoryId == request.CategoryId.Value));
        }

        // Filter by Subject (either registered or offered via published service)
        if (request.SubjectId.HasValue)
        {
            query = query.Where(t => t.Services.Any(s => s.Status == ServiceStatus.Published && s.SubjectId == request.SubjectId.Value) ||
                                     t.TutorSubjects.Any(ts => ts.SubjectId == request.SubjectId.Value && ts.IsActive));
        }

        // Existential Price filter over published Services
        if (request.MinPrice.HasValue || request.MaxPrice.HasValue)
        {
            query = query.Where(t => t.Services.Any(s =>
                s.Status == ServiceStatus.Published &&
                (!request.MinPrice.HasValue || s.Price >= request.MinPrice.Value) &&
                (!request.MaxPrice.HasValue || s.Price <= request.MaxPrice.Value)));
        }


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

        // Filter by Degree Level from Approved Application
        if (!string.IsNullOrWhiteSpace(request.DegreeLevel))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.DegreeLevel)) + "%";
            query = query.Where(t => t.User.TutorApplications.Any(a =>
                a.Status == TutorApplicationStatus.Approved &&
                ((a.DegreeLevel != null && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.DegreeLevel)!.ToLower(), pattern, @"\")) ||
                  EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.Education)!.ToLower(), pattern, @"\"))));
        }

        // Filter by University from Approved Application
        if (!string.IsNullOrWhiteSpace(request.University))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.University)) + "%";
            query = query.Where(t => t.User.TutorApplications.Any(a =>
                a.Status == TutorApplicationStatus.Approved &&
                ((a.University != null && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.University)!.ToLower(), pattern, @"\")) ||
                  EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.Education)!.ToLower(), pattern, @"\"))));
        }

        // Filter by Certification from Approved Application
        if (!string.IsNullOrWhiteSpace(request.Certification))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Certification)) + "%";
            query = query.Where(t => t.User.TutorApplications.Any(a =>
                a.Status == TutorApplicationStatus.Approved &&
                ((a.Certifications != null && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(a.Certifications)!.ToLower(), pattern, @"\")) ||
                  EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.Bio)!.ToLower(), pattern, @"\") ||
                  EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.Education)!.ToLower(), pattern, @"\"))));
        }

        // Search by keyword (tutor full name, service title, subject name, or category name)
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = VietnameseSearch.NormalizeTerm(request.Search);
            // A subject query must match a subject actually taught, rather than
            // a broad parent category or incidental words in a package title.
            var subjectIds = await _context.Subjects.AsNoTracking()
                .Where(s => VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower() == term ||
                    VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower().StartsWith(term + " "))
                .Select(s => s.Id).ToListAsync(cancellationToken);
            if (subjectIds.Count > 0)
            {
                query = query.Where(t =>
                    t.Services.Any(s => s.Status == ServiceStatus.Published && subjectIds.Contains(s.SubjectId)) ||
                    t.TutorSubjects.Any(ts => ts.IsActive && subjectIds.Contains(ts.SubjectId)));
            }
            else
            {
                var pattern = "%" + VietnameseSearch.EscapeLikePattern(term) + "%";
                query = query.Where(t =>
                    EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.User.FullName)!.ToLower(), pattern, @"\") ||
                    t.Services.Any(s => s.Status == ServiceStatus.Published && (
                        EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Title)!.ToLower(), pattern, @"\") ||
                        EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Subject.Name)!.ToLower(), pattern, @"\"))) ||
                    t.TutorSubjects.Any(ts => ts.IsActive && (
                        EF.Functions.Like(VietnameseSearch.UnaccentImmutable(ts.Subject.Name)!.ToLower(), pattern, @"\") ||
                        EF.Functions.Like(VietnameseSearch.UnaccentImmutable(ts.Subject.Category.Name)!.ToLower(), pattern, @"\"))));
            }
        }

        // Sorting (deterministic: business key first, Id tiebreaker last per repo convention)
        query = request.SortBy?.ToLower() switch
        {
            "price_asc" => query.OrderBy(t => t.Services.Where(s => s.Status == ServiceStatus.Published).Min(s => s.Price)).ThenBy(t => t.Id),
            "price_desc" => query.OrderByDescending(t => t.Services.Where(s => s.Status == ServiceStatus.Published).Max(s => s.Price)).ThenBy(t => t.Id),
            "reviews" => query.OrderByDescending(t => publicReviews.Count(r => r.Enrollment.TutorProfileId == t.Id)).ThenByDescending(t => (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m)).ThenBy(t => t.Id),
            "exp_desc" or "experience_desc" => query.OrderByDescending(t => t.ExperienceYears).ThenByDescending(t => (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m)).ThenBy(t => t.Id),
            "rating_desc" => query.OrderByDescending(t => (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m)).ThenByDescending(t => publicReviews.Count(r => r.Enrollment.TutorProfileId == t.Id)).ThenBy(t => t.Id),
            _ => query.OrderByDescending(t => (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m)).ThenByDescending(t => publicReviews.Count(r => r.Enrollment.TutorProfileId == t.Id)).ThenBy(t => t.Id)
        };

        var totalCount = await query.CountAsync(cancellationToken);

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 100 ? 100 : request.PageSize);

        var items = (await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new TutorSummaryDto(
                t.Id,
                t.UserId,
                t.User.FullName,
                t.User.AvatarUrl,
                t.Bio,
                t.Education,
                t.ExperienceYears,
                (publicReviews.Where(r => r.Enrollment.TutorProfileId == t.Id).Average(r => (decimal?)r.Rating) ?? 0m),
                publicReviews.Count(r => r.Enrollment.TutorProfileId == t.Id),
                t.TutorSubjects.Where(ts => ts.IsActive).Select(ts => ts.Subject.Name).ToList(),
                t.Services.Where(s => s.Status == ServiceStatus.Published).Select(s => (decimal?)s.Price).Min(),
                t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                t.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.University)
                    .FirstOrDefault(),
                t.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.Major)
                    .FirstOrDefault(),
                t.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.DegreeLevel)
                    .FirstOrDefault(),
                t.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.Certifications)
                    .FirstOrDefault(),
                t.User.TutorApplications
                    .Where(a => a.Status == TutorApplicationStatus.Approved)
                    .Select(a => a.Achievements)
                    .FirstOrDefault()
            ))
            .ToListAsync(cancellationToken))
            .Select(item => item with { RatingAvg = Math.Round(item.RatingAvg, 2) })
            .ToList();

        return new PagedResult<TutorSummaryDto>(items, totalCount, pageNumber, pageSize);
    }
}
