using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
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

namespace TutorHub.Application.Features.Categories.DeleteCategory;

public class DeleteCategoryCommandHandler : IRequestHandler<DeleteCategoryCommand, Unit>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService _auditLogService;
    private readonly IClock _clock;

    public DeleteCategoryCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IAuditLogService auditLogService,
        IClock clock)
    {
        _context = context;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
        _clock = clock;
    }

    public async Task<Unit> Handle(DeleteCategoryCommand request, CancellationToken cancellationToken)
    {
        var category = await _context.Categories
            .Include(c => c.Subjects)
            .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken);

        if (category == null)
        {
            throw new NotFoundException("Category", request.Id);
        }

        if (category.Subjects.Any(s => !s.IsDeleted))
        {
            throw new ConflictException("Cannot delete category because it contains active subjects. Please delete or reassign subjects first.");
        }

        var userId = _currentUserService.UserIdOrThrow();

        category.SoftDelete(userId, _clock.UtcNow);

        await _auditLogService.LogAsync(
            action: "CATEGORY_SOFT_DELETED",
            entityName: "Category",
            entityId: category.Id.ToString(),
            userId: userId,
            oldValues: new { category.Name, IsDeleted = false },
            newValues: new { IsDeleted = true, category.DeletedAt },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }
}
