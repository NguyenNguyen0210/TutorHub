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
using TutorHub.Application.Abstractions.Concurrency;

namespace TutorHub.Application.Features.Users.SuspendUser;

public class SuspendUserCommandHandler : IRequestHandler<SuspendUserCommand, AdminUserSummaryDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITutorProfileCacheService _tutorCache;
    private readonly IServiceDetailCacheService _serviceCache;

    public SuspendUserCommandHandler(
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock,
        ITutorProfileCacheService? tutorCache = null,
        IServiceDetailCacheService? serviceCache = null)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _tutorCache = tutorCache ?? NoOpTutorProfileCacheService.Instance;
        _serviceCache = serviceCache ?? NoOpServiceDetailCacheService.Instance;
    }

    public async Task<AdminUserSummaryDto> Handle(SuspendUserCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        await using var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        await _transactionLock.AcquireAsync(_context, "admin:last-active", cancellationToken);

        // 1. Self-lockout Invariant: Admin cannot suspend themselves
        if (request.UserId == adminId)
        {
            throw new ConflictException("Admin cannot suspend their own account.");
        }

        // 2. Find target user
        var user = await _context.Users
            .Include(u => u.TutorApplications)
            .Include(u => u.TutorProfile).ThenInclude(t => t!.Services)
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user == null)
        {
            throw new NotFoundException("User", request.UserId);
        }

        // 3. Last Active Admin Invariant
        if (user.Role == UserRole.Admin && user.Status == AccountStatus.Active)
        {
            var activeAdminCount = await _context.Users
                .CountAsync(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active, cancellationToken);

            if (activeAdminCount <= 1)
            {
                throw new ConflictException("Cannot suspend the last active administrator on the platform.");
            }
        }

        var previousStatus = user.Status;

        // 4. Domain state transition (enforces state validity)
        try
        {
            user.Suspend();
        }
        catch (InvalidOperationException ex)
        {
            throw new ConflictException(ex.Message);
        }


        // 5. Active Refresh Tokens Revocation (Side-effect)
        var nowUtc = _clock.UtcNow;
        var activeTokens = await _context.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.ExpiresAt > nowUtc)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.Revoke(nowUtc, RevocationReason.AccountDisabled);
        }

        // 6. Central Append-Only Audit Trail Logging
        await _auditLogService.LogAsync(
            action: "USER_SUSPENDED",
            entityName: "User",
            entityId: user.Id.ToString(),
            userId: adminId,
            oldValues: new { status = previousStatus.ToString() },
            newValues: new { status = user.Status.ToString(), reason = request.Reason },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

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
