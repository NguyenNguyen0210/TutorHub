using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.CancelSession;

public class CancelSessionCommandHandler : IRequestHandler<CancelSessionCommand, SessionDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IStudentWalletService _studentWalletService;
    private readonly ISessionSchedulePolicy _policy;

    public CancelSessionCommandHandler(
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IStudentWalletService studentWalletService,
        ISessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _studentWalletService = studentWalletService;
        _policy = policy;
    }

    public async Task<SessionDto> Handle(CancelSessionCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var trimmedReason = request.Reason?.Trim() ?? string.Empty;

        // Lock order: Session -> Enrollment -> Wallets (ORDER BY Id FOR UPDATE).
        await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {request.SessionId} FOR UPDATE", cancellationToken);

        await _transactionLock.LockEnrollmentForSessionAsync(_context, request.SessionId, cancellationToken);

        var session = await _context.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(t => t.User)
            .Include(s => s.Enrollment).ThenInclude(e => e.Subject)
            .Include(s => s.Enrollment).ThenInclude(e => e.Sessions)
            .FirstOrDefaultAsync(s => s.Id == request.SessionId, cancellationToken);

        if (session == null)
        {
            throw new NotFoundException("Session", request.SessionId);
        }

        var enrollment = session.Enrollment;
        if (enrollment == null)
        {
            throw new NotFoundException("Enrollment", session.EnrollmentId);
        }

        // 1. Authorization: only a participant of the enrollment.
        if (enrollment.StudentProfile.UserId != userId &&
            enrollment.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to cancel this session.");
        }

        // 2. Enrollment must be Active.
        if (enrollment.Status != EnrollmentStatus.Active)
        {
            throw new ConflictException($"Cannot cancel a session of an enrollment in '{enrollment.Status}' status.");
        }

        // 3. Domain gate: Unscheduled, or Scheduled with future StartAt.
        var now = _clock.UtcNow;
        var oldStatus = session.Status;
        try
        {
            session.Cancel(trimmedReason, now);
        }
        catch (ArgumentException ex)
        {
            throw new BadRequestException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new ConflictException(ex.Message);
        }

        // 3b. Minimum-notice rule for a Scheduled session (runs after Cancel so an already-started
        // session still maps to 409 Conflict; nothing is persisted yet if notice fails).
        if (oldStatus == SessionStatus.Scheduled &&
            session.StartAt is { } startAt && session.EndAt is { } endAt)
        {
            _policy.RequireMinimumNotice(startAt, endAt, "cancelled");
        }

        // 4. Re-evaluate contract lifecycle (FR-SESSION-007).
        enrollment.EvaluateCompletion(now);

        // 5. Financial Escrow Adjustment & Direct Student-Wallet Refund.
        try
        {
            if (session.SessionPrice > 0)
            {
                var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(
                    _context, _transactionLock, enrollment.TutorProfile.UserId, enrollment.StudentProfile.UserId, cancellationToken);

                var tutorWallet = lockedWallets.FirstOrDefault(w =>
                    w.UserId == enrollment.TutorProfile.UserId || w.TutorProfileId == enrollment.TutorProfileId);

                if (tutorWallet == null)
                {
                    throw new InvalidOperationException("Financial invariant violated: Tutor wallet not found for escrow debit during single session cancellation.");
                }

                var escrowLedger = tutorWallet.DebitPending(
                    session.SessionPrice,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.EscrowReleaseDebit,
                        ReferenceType: "SessionCancellation",
                        ReferenceId: session.Id,
                        Description: $"Hoàn học phí tạm giữ khi hủy buổi #{session.SessionNumber}",
                        Reason: trimmedReason,
                        CreatedByUserId: userId));
                if (_context.WalletTransactions != null)
                {
                    _context.WalletTransactions.Add(escrowLedger);
                }

                var studentWallet = lockedWallets.FirstOrDefault(w =>
                    w.UserId == enrollment.StudentProfile.UserId || w.StudentProfileId == enrollment.StudentProfileId);

                await _studentWalletService.CreditRefundAsync(
                    studentWallet,
                    enrollment.StudentProfileId,
                    enrollment.StudentProfile.UserId,
                    session.SessionPrice,
                    "SessionCancellation",
                    session.Id,
                    $"Hoàn tiền hủy buổi #{session.SessionNumber}",
                    now,
                    reason: trimmedReason,
                    cancellationToken: cancellationToken);

                var refundTx = Transaction.CreateRefund(
                    bookingId: enrollment.BookingId,
                    sessionId: session.Id,
                    disputeId: null,
                    originalPayout: null,
                    amount: session.SessionPrice,
                    paymentGatewayRef: $"WalletRefund-Session-{session.Id:N}",
                    description: $"Single session cancellation refund (Session #{session.SessionNumber})",
                    now: now);
                refundTx.Status = TransactionStatus.Succeeded;
                refundTx.RefundedAt = now;
                refundTx.SettlementRequired = false;
                _context.Transactions.Add(refundTx);

                _context.AddOutboxMessage(new RefundCreatedEvent(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(session.SessionPrice),
                    refundTx.Id,
                    Guid.NewGuid(),
                    1,
                    now));

                _context.AddOutboxMessage(new RefundCompletedEvent(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(session.SessionPrice),
                    refundTx.Id,
                    Guid.NewGuid(),
                    1,
                    now));
            }

            _context.AddOutboxMessage(new SessionCancelledEvent(
                session.Id,
                enrollment.Id,
                enrollment.StudentProfile.UserId,
                enrollment.TutorProfile.UserId,
                trimmedReason));

            await _context.CancelPendingOutboxMessagesAsync(session.Id, BusinessEventTypes.SessionReminderDue, cancellationToken);

            await _auditLogService.LogAsync(
                action: "SESSION_CANCELLED",
                entityName: "Session",
                entityId: session.Id.ToString(),
                userId: userId,
                oldValues: new { status = oldStatus.ToString() },
                newValues: new { status = "Cancelled", reason = trimmedReason, refundAmount = session.SessionPrice },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }

        return SessionMapper.ToDto(session);
    }
}
