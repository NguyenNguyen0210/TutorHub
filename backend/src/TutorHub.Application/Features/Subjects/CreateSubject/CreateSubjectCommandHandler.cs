using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Categories;
using TutorHub.Application.Features.Subjects.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Subjects.CreateSubject;

public class CreateSubjectCommandHandler : IRequestHandler<CreateSubjectCommand, AdminSubjectDto>
{
    private readonly IAppDbContext _context;
    private readonly IRedisCache _cache;

    public CreateSubjectCommandHandler(IAppDbContext context, IRedisCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<AdminSubjectDto> Handle(CreateSubjectCommand request, CancellationToken cancellationToken)
    {
        // 1. Verify Category exists and is Active
        var category = await _context.Categories
            .FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken);

        if (category == null)
        {
            throw new NotFoundException("Category", request.CategoryId);
        }

        if (!category.IsActive)
        {
            throw new ConflictException("Cannot add subject to an inactive category.");
        }

        var normalizedName = request.Name.Trim();

        // 2. Case-insensitive uniqueness check within the same category
        var exists = await _context.Subjects
            .AnyAsync(s => s.CategoryId == request.CategoryId && s.Name.ToLower() == normalizedName.ToLower(), cancellationToken);

        if (exists)
        {
            throw new ConflictException("Subject name already exists in this category.");
        }

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            CategoryId = category.Id,
            IsActive = true
        };

        _context.Subjects.Add(subject);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.SubjectsActiveNameIndex))
        {
            throw new ConflictException("Subject name already exists in this category.");
        }

        await _cache.RemoveAsync(CatalogCacheKeys.All);

        return new AdminSubjectDto(
            subject.Id,
            subject.Name,
            category.Id,
            category.Name,
            subject.IsActive,
            0,
            0
        );
    }
}
