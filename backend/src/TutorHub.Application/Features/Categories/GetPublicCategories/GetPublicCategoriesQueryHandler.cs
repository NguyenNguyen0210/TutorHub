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
using TutorHub.Application.Features.Categories.DTOs;
using TutorHub.Application.Features.Subjects.DTOs;

namespace TutorHub.Application.Features.Categories.GetPublicCategories;

public class GetPublicCategoriesQueryHandler : IRequestHandler<GetPublicCategoriesQuery, IReadOnlyList<PublicCategoryDto>>
{
    private readonly IAppDbContext _context;

    public GetPublicCategoriesQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<PublicCategoryDto>> Handle(GetPublicCategoriesQuery request, CancellationToken cancellationToken)
    {
        return await _context.Categories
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
    }
}
