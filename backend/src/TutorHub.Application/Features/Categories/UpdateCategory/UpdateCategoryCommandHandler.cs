using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Categories.DTOs;

namespace TutorHub.Application.Features.Categories.UpdateCategory;

public class UpdateCategoryCommandHandler : IRequestHandler<UpdateCategoryCommand, AdminCategoryDto>
{
    private readonly IAppDbContext _context;
    private readonly IRedisCache _cache;

    public UpdateCategoryCommandHandler(IAppDbContext context, IRedisCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<AdminCategoryDto> Handle(UpdateCategoryCommand request, CancellationToken cancellationToken)
    {
        var category = await _context.Categories
            .Include(c => c.Subjects)
            .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken);

        if (category == null)
        {
            throw new NotFoundException("Category", request.Id);
        }

        var normalizedName = request.Name.Trim();

        var exists = await _context.Categories
            .AnyAsync(c => c.Id != request.Id && c.Name.ToLower() == normalizedName.ToLower(), cancellationToken);

        if (exists)
        {
            throw new ConflictException("Category name already exists.");
        }

        category.Name = normalizedName;
        category.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        category.IsActive = request.IsActive;

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.CategoriesActiveNameIndex))
        {
            throw new ConflictException("Category name already exists.");
        }

        await _cache.RemoveAsync(CatalogCacheKeys.All);

        return new AdminCategoryDto(
            category.Id,
            category.Name,
            category.Description,
            category.IsActive,
            category.Subjects.Count
        );
    }
}
