using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Categories.DTOs;
using TutorHub.Application.Features.Subjects.DTOs;

namespace TutorHub.Application.Features.Categories.GetPublicCategories;

public class GetPublicCategoriesQueryHandler : IRequestHandler<GetPublicCategoriesQuery, IReadOnlyList<PublicCategoryDto>>
{
    private readonly IAppDbContext _context;
    private readonly IRedisCache _cache;

    public GetPublicCategoriesQueryHandler(IAppDbContext context, IRedisCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<IReadOnlyList<PublicCategoryDto>> Handle(GetPublicCategoriesQuery request, CancellationToken cancellationToken)
    {
        var cached = await _cache.GetAsync<List<PublicCategoryDto>>(CatalogCacheKeys.PublicCategories, cancellationToken);
        if (cached is not null)
        {
            return cached;
        }

        var categories = await _context.Categories
            .AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.Name)
            .Select(c => new PublicCategoryDto(
                c.Id,
                c.Name,
                c.Description,
                c.Subjects
                    .Where(s => s.IsActive)
                    .OrderBy(s => s.Name)
                    .Select(s => new PublicSubjectDto(s.Id, s.Name, c.Id, c.Name))
                    .ToList()
            ))
            .ToListAsync(cancellationToken);

        await _cache.SetAsync(CatalogCacheKeys.PublicCategories, categories, CatalogCacheKeys.Ttl, cancellationToken);
        return categories;
    }
}
