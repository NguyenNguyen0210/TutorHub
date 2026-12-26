using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Categories.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Categories.CreateCategory;

public class CreateCategoryCommandHandler : IRequestHandler<CreateCategoryCommand, AdminCategoryDto>
{
    private readonly IAppDbContext _context;
    private readonly IRedisCache _cache;

    public CreateCategoryCommandHandler(IAppDbContext context, IRedisCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<AdminCategoryDto> Handle(CreateCategoryCommand request, CancellationToken cancellationToken)
    {
        var normalizedName = request.Name.Trim();

        // Case-insensitive uniqueness check
        var exists = await _context.Categories
            .AnyAsync(c => c.Name.ToLower() == normalizedName.ToLower(), cancellationToken);

        if (exists)
        {
            throw new ConflictException("Category name already exists.");
        }

        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            IsActive = true
        };

        _context.Categories.Add(category);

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
            0
        );
    }
}
