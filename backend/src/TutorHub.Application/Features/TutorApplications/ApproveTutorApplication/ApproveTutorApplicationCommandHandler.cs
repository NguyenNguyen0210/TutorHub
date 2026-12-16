using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.TutorApplications.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;

public class ApproveTutorApplicationCommandHandler
    : IRequestHandler<ApproveTutorApplicationCommand, AdminTutorApplicationDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService? _auditLogService;

    public ApproveTutorApplicationCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock,
        IAuditLogService? auditLogService = null)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
    }

    public async Task<AdminTutorApplicationDto> Handle(
        ApproveTutorApplicationCommand request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        await using var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"TutorApplications\" WHERE \"Id\" = {request.ApplicationId} FOR UPDATE",
            cancellationToken);

        var application = await _context.TutorApplications
            .Include(a => a.User)
            .FirstOrDefaultAsync(a => a.Id == request.ApplicationId, cancellationToken);

        if (application == null)
            throw new NotFoundException("TutorApplication", request.ApplicationId);

        var previousStatus = application.Status.ToString();

        // Domain invariant — throws if not Pending (serialized by FOR UPDATE on TutorApplications.Id)
        application.Approve(userId);

        // Create TutorProfile from application snapshot
        var profileExists = await _context.TutorProfiles
            .AnyAsync(p => p.UserId == application.UserId, cancellationToken);

        if (profileExists)
            throw new ConflictException(
                "A TutorProfile already exists for this user. " +
                "This may indicate the application was already approved.");

        if (application.User.Role != UserRole.Tutor)
        {
            application.User.Role = UserRole.Tutor;
        }

        var tutorProfileId = Guid.NewGuid();

        var profile = new TutorProfile
        {
            Id = tutorProfileId,
            UserId = application.UserId,
            Bio = application.Bio,
            Education = application.Education,
            ExperienceYears = application.ExperienceYears,
        };

        _context.TutorProfiles.Add(profile);

        var wallet = await _context.Wallets
            .FirstOrDefaultAsync(w => w.UserId == application.UserId, cancellationToken);
        if (wallet == null)
        {
            var now = _clock.UtcNow;
            _context.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = application.UserId,
                TutorProfileId = tutorProfileId,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        else
        {
            wallet.TutorProfileId = tutorProfileId;
        }

        if (_auditLogService != null)
        {
            await _auditLogService.LogAsync(
                action: "TutorApplicationApproved",
                entityName: "TutorApplication",
                entityId: application.Id.ToString(),
                userId: userId,
                oldValues: new { status = previousStatus },
                newValues: new { status = application.Status.ToString(), applicantUserId = application.UserId, tutorProfileId },
                cancellationToken: cancellationToken);
        }

        // Enqueue Outbox Message in same DB transaction
        _context.AddOutboxMessage(new TutorApplicationApprovedEvent(
            application.Id,
            application.UserId,
            userId));

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null)
                await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(
            DbUpdateExceptionExtensions.TutorApplicationsActivePerUserIndex,
            DbUpdateExceptionExtensions.TutorProfilesUserIdIndex,
            DbUpdateExceptionExtensions.WalletsUserIdIndex))
        {
            if (transaction != null)
                await transaction.RollbackAsync(cancellationToken);
            throw new ConflictException(
                "This user already has an approved tutor application, tutor profile, or wallet created concurrently. Please retry.");
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        return AdminTutorApplicationDto.From(application);
    }
}
