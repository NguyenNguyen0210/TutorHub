using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Categories;
using TutorHub.Application.Features.Subjects.DTOs;

namespace TutorHub.Application.Features.Subjects.GetPublicSubjects;

public class GetPublicSubjectsQueryHandler : IRequestHandler<GetPublicSubjectsQuery, PagedResult<PublicSubjectDto>>
{
    private readonly IAppDbContext _context;
    private readonly IRedisCache _cache;

    public GetPublicSubjectsQueryHandler(IAppDbContext context, IRedisCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<PagedResult<PublicSubjectDto>> Handle(GetPublicSubjectsQuery request, CancellationToken cancellationToken)
    {
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 20 : (request.PageSize > 50 ? 50 : request.PageSize);

        // Cache-Aside for browse/filter queries; keep PostgreSQL unaccent search for free-text queries.
        if (string.IsNullOrWhiteSpace(request.Search))
        {
            var allSubjects = await _cache.GetAsync<List<PublicSubjectDto>>(CatalogCacheKeys.PublicSubjects, cancellationToken);
            if (allSubjects is null)
            {
                allSubjects = await _context.Subjects
                    .AsNoTracking()
                    .Where(s => s.IsActive && s.Category.IsActive)
                    .OrderBy(s => s.Name)
                    .ThenBy(s => s.Id)
                    .Select(s => new PublicSubjectDto(
                        s.Id,
                        s.Name,
                        s.CategoryId,
                        s.Category.Name
                    ))
                    .ToListAsync(cancellationToken);

                await _cache.SetAsync(CatalogCacheKeys.PublicSubjects, allSubjects, CatalogCacheKeys.Ttl, cancellationToken);
            }

            IEnumerable<PublicSubjectDto> filtered = allSubjects;
            if (request.CategoryId.HasValue)
            {
                filtered = filtered.Where(s => s.CategoryId == request.CategoryId.Value);
            }

            var matched = filtered.ToList();
            var pageItems = matched
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            return new PagedResult<PublicSubjectDto>(pageItems, matched.Count, pageNumber, pageSize);
        }

        // Public Invariant: Subject must be active AND Category must be active
        var query = _context.Subjects
            .AsNoTracking()
            .Where(s => s.IsActive && s.Category.IsActive);

        if (request.CategoryId.HasValue)
        {
            query = query.Where(s => s.CategoryId == request.CategoryId.Value);
        }

        var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Search)) + "%";
        query = query.Where(s => EF.Functions.Like(
            VietnameseSearch.UnaccentImmutable(s.Name)!.ToLower(),
            pattern, @"\"));

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(s => s.Name)
            .ThenBy(s => s.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new PublicSubjectDto(
                s.Id,
                s.Name,
                s.CategoryId,
                s.Category.Name
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<PublicSubjectDto>(
            items,
            totalCount,
            pageNumber,
            pageSize
        );
    }
}
