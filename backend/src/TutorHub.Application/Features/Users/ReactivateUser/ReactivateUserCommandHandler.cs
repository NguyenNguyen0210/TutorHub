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
using TutorHub.Application.Features.Tutors.Common;
using TutorHub.Application.Features.Users.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.ReactivateUser;

public class ReactivateUserCommandHandler : IRequestHandler<ReactivateUserCommand, AdminUserSummaryDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITutorProfileCacheService _tutorCache;
    private readonly IServiceDetailCacheService _serviceCache;

    public ReactivateUserCommandHandler(
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        ITutorProfileCacheService? tutorCache = null,
        IServiceDetailCacheService? serviceCache = null)
    {
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _tutorCache = tutorCache ?? NoOpTutorProfileCacheService.Instance;
        _serviceCache = serviceCache ?? NoOpServiceDetailCacheService.Instance;
    }

    public async Task<AdminUserSummaryDto> Handle(ReactivateUserCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        // 1. Find target user
        var user = await _context.Users
            .Include(u => u.TutorApplications)
            .Include(u => u.TutorProfile).ThenInclude(t => t!.Services)
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user == null)
        {
            throw new NotFoundException("User", request.UserId);
        }

        // 2. Domain state transition (enforces Suspended -> Active)
        var previousStatus = user.Status;
        try
        {
            user.Reactivate();
        }
        catch (InvalidOperationException ex)
        {
            throw new ConflictException(ex.Message);
        }

        // 3. Central Append-Only Audit Trail Logging
        await _auditLogService.LogAsync(
            action: "USER_REACTIVATED",
            entityName: "User",
            entityId: user.Id.ToString(),
            userId: adminId,
            oldValues: new { status = previousStatus.ToString() },
            newValues: new { status = user.Status.ToString(), reason = "Reactivated by administrator" },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        if (user.TutorProfile != null)
        {
            await TutorCacheInvalidation.InvalidateTutorAndServicesAsync(
                _tutorCache, _serviceCache, user.TutorProfile.Id, user.TutorProfile.Services.Select(s => s.Id), cancellationToken);
        }

        var latestAppStatus = user.TutorApplications
            .OrderBy(a => a.Status == TutorApplicationStatus.Approved ? 0 : a.Status == TutorApplicationStatus.Pending ? 1 : 2)
            .ThenByDescending(a => a.SubmittedAt)
            .Select(a => a.Status.ToString())
            .FirstOrDefault();

        return new AdminUserSummaryDto(
            Id: user.Id,
            Email: user.Email,
            FullName: user.FullName,
            Phone: user.Phone,
            AvatarUrl: user.AvatarUrl,
            Role: user.Role,
            Status: user.Status,
            CreatedAt: user.CreatedAt,
            TutorApplicationStatus: latestAppStatus
        );
    }
}
