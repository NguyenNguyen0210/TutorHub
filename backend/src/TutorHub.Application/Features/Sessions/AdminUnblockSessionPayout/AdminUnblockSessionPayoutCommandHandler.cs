using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Sessions.AdminUnblockSessionPayout;

public class AdminUnblockSessionPayoutCommandHandler : IRequestHandler<AdminUnblockSessionPayoutCommand, SessionDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService _auditLogService;
    private readonly ITransactionLock _transactionLock;

    public AdminUnblockSessionPayoutCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        IAuditLogService auditLogService,
        ITransactionLock transactionLock)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<SessionDto> Handle(AdminUnblockSessionPayoutCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();
        var trimmedReason = request.Reason.Trim();

        await using var tx = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        try
        {
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {request.SessionId} FOR UPDATE",
                cancellationToken);

            var session = await _context.Sessions
                .Where(s => s.Id == request.SessionId)
                .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(tp => tp.User)
                .Include(s => s.Enrollment).ThenInclude(e => e.Subject)
                .FirstOrDefaultAsync(cancellationToken);

            if (session == null)
            {
                throw new NotFoundException(nameof(Session), request.SessionId);
            }

            var now = _clock.UtcNow;
            var previousBlockReason = session.PayoutBlockedReason;

            session.UnblockPayout(now);

            await _auditLogService.LogAsync(
                action: "SESSION_PAYOUT_UNBLOCKED",
                entityName: nameof(Session),
                entityId: session.Id.ToString(),
                userId: adminId,
                oldValues: new { PayoutBlockedReason = previousBlockReason },
                newValues: new { PayoutBlockedReason = (string?)null, Reason = trimmedReason },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);

            return SessionMapper.ToDto(session);
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
