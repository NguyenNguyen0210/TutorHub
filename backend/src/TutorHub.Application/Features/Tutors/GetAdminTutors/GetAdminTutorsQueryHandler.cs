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
using TutorHub.Application.Features.Reviews.Common;
using TutorHub.Application.Features.TutorApplications.DTOs;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetAdminTutors;

public class GetAdminTutorsQueryHandler : IRequestHandler<GetAdminTutorsQuery, PagedResult<AdminTutorProfileDto>>
{
    private readonly IAppDbContext _context;

    public GetAdminTutorsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<AdminTutorProfileDto>> Handle(GetAdminTutorsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.TutorProfiles
            .AsNoTracking()
            .Include(t => t.User)
                .ThenInclude(u => u.TutorApplications)
            .Include(t => t.TutorSubjects)
                .ThenInclude(ts => ts.Subject)
                    .ThenInclude(s => s.Category)
            .AsQueryable();

        if (request.Status.HasValue)
        {
            query = query.Where(t => t.User.TutorApplications.Any(a => a.Status == request.Status.Value));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Search)) + "%";
            query = query.Where(t =>
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.User.FullName)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(t.User.Email)!.ToLower(), pattern, @"\"));
        }

        query = query.OrderByDescending(t => t.User.CreatedAt);

        var totalCount = await query.CountAsync(cancellationToken);

        var pageRows = await query
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(t => new
            {
                t.Id,
                t.UserId,
                t.User.FullName,
                t.User.Email,
                t.User.AvatarUrl,
                t.Bio,
                t.Education,
                t.ExperienceYears,
                ApplicationStatus = t.User.TutorApplications
                    .OrderBy(a => a.Status == TutorApplicationStatus.Approved ? 0 : a.Status == TutorApplicationStatus.Pending ? 1 : 2)
                    .ThenByDescending(a => a.SubmittedAt)
                    .Select(a => a.Status.ToString())
                    .FirstOrDefault() ?? "Unknown",
                t.User.CreatedAt,
                // NOTE: kept inline (not TutorSubjectMapper) — this projection is
                // translated to SQL and EF cannot translate static mapper calls.
                Subjects = t.TutorSubjects.Select(ts => new TutorSubjectDto(
                    ts.Id,
                    ts.SubjectId,
                    ts.Subject.Name,
                    ts.Subject.CategoryId,
                    ts.Subject.Category.Name,
                    ts.IsActive
                )).ToList()
            })
            .ToListAsync(cancellationToken);

        var ratingMap = await _context.GetTutorRatingsAsync(
            pageRows.Select(r => r.Id).ToList(),
            cancellationToken);

        var items = pageRows.Select(t =>
        {
            var stats = ratingMap.GetValueOrDefault(t.Id);
            return new AdminTutorProfileDto(
                t.Id,
                t.UserId,
                t.FullName,
                t.Email,
                t.AvatarUrl,
                t.Bio,
                t.Education,
                t.ExperienceYears,
                t.ApplicationStatus,
                stats.RatingAvg,
                stats.TotalReviews,
                t.CreatedAt,
                t.Subjects);
        }).ToList();

        return new PagedResult<AdminTutorProfileDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
