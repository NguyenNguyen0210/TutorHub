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
using TutorHub.Application.Features.Subjects.DTOs;

namespace TutorHub.Application.Features.Subjects.GetAdminSubjects;

public class GetAdminSubjectsQueryHandler : IRequestHandler<GetAdminSubjectsQuery, PagedResult<AdminSubjectDto>>
{
    private readonly IAppDbContext _context;

    public GetAdminSubjectsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<AdminSubjectDto>> Handle(GetAdminSubjectsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Subjects
            .AsNoTracking()
            .Include(s => s.Category)
            .Include(s => s.TutorSubjects)
            .AsQueryable();

        if (request.CategoryId.HasValue)
        {
            query = query.Where(s => s.CategoryId == request.CategoryId.Value);
        }

        if (request.IsActive.HasValue)
        {
            query = query.Where(s => s.IsActive == request.IsActive.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Search)) + "%";
            query = query.Where(s =>
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(s.Category.Name)!.ToLower(), pattern, @"\"));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 50 ? 50 : request.PageSize);

        var items = await query
            .OrderBy(s => s.Category.Name)
            .ThenBy(s => s.Name)
            .ThenBy(s => s.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new AdminSubjectDto(
                s.Id,
                s.Name,
                s.CategoryId,
                s.Category.Name,
                s.IsActive,
                s.TutorSubjects.Count,
                _context.Bookings.Count(b => b.SubjectId == s.Id)
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<AdminSubjectDto>(
            items,
            totalCount,
            pageNumber,
            pageSize
        );
    }
}
