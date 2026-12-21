using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.TutorApplications.DTOs;

namespace TutorHub.Application.Features.TutorApplications.RejectTutorApplication;

public class RejectTutorApplicationCommandHandler
    : IRequestHandler<RejectTutorApplicationCommand, AdminTutorApplicationDto>
{
    private readonly NotificationService _notifications;
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService? _auditLogService;

    public RejectTutorApplicationCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock,
        IAuditLogService? auditLogService = null)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
    }

    public async Task<AdminTutorApplicationDto> Handle(
        RejectTutorApplicationCommand request,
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

        // Domain invariant — throws if not Pending, or reason is empty
        application.Reject(request.Reason, userId);

        if (_auditLogService != null)
        {
            await _auditLogService.LogAsync(
                action: "TutorApplicationRejected",
                entityName: "TutorApplication",
                entityId: application.Id.ToString(),
                userId: userId,
                oldValues: new { status = previousStatus },
                newValues: new { status = application.Status.ToString(), applicantUserId = application.UserId, reason = application.RejectionReason },
                cancellationToken: cancellationToken);
        }

        var messages = await _notifications.CreateAsync(new TutorApplicationRejectedNotice(
            application.Id,
            application.UserId,
            request.Reason), cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);

        return AdminTutorApplicationDto.From(application);
    }
}
