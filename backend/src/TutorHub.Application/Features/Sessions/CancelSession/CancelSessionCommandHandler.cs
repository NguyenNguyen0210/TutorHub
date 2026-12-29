using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.CancelSession;

public class CancelSessionCommandHandler : IRequestHandler<CancelSessionCommand, SessionDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IStudentWalletService _studentWalletService;
    private readonly SessionSchedulePolicy _policy;

    public CancelSessionCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IStudentWalletService studentWalletService,
        SessionSchedulePolicy policy)
    {
        _notifications = notifications;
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

        await using var tx = _context.Database?.IsRelational() == true
            ? await _context.Database.BeginTransactionAsync(cancellationToken)
            : null;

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
        await ReminderSchedulingService.CancelPendingAsync(_context, [session.Id], cancellationToken);

        // 5. Financial Escrow Adjustment & Direct Student-Wallet Refund.
        try
        {
            IReadOnlyList<NotificationMessage> refundMessages = [];
            if (session.SessionPrice > 0)
            {
                await _studentWalletService.EnsureWalletExistsAsync(
                    enrollment.StudentProfileId, enrollment.StudentProfile.UserId, now, cancellationToken);

                var tutorUserId = enrollment.TutorProfile.UserId;
                var studentUserId = enrollment.StudentProfile.UserId;
                var wallets = await _context.Wallets
                    .Where(w => w.UserId == tutorUserId || w.UserId == studentUserId)
                    .ToListAsync(cancellationToken);

                var tutorWallet = wallets.FirstOrDefault(w => w.UserId == tutorUserId);

                if (tutorWallet == null)
                {
                    throw new InvalidOperationException("Financial invariant violated: Tutor wallet not found for escrow debit during single session cancellation.");
                }

                if (tutorWallet.TutorProfileId.HasValue && tutorWallet.TutorProfileId.Value != enrollment.TutorProfileId)
                {
                    throw new InvalidOperationException(
                        $"Tutor wallet '{tutorWallet.Id}' does not belong to TutorProfile '{enrollment.TutorProfileId}' (User '{tutorUserId}').");
                }

                if (tutorWallet.TutorProfileId is null)
                {
                    tutorWallet.TutorProfileId = enrollment.TutorProfileId;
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
                _context.WalletTransactions.Add(escrowLedger);

                var studentWallet = wallets.FirstOrDefault(w => w.UserId == studentUserId);

                await _studentWalletService.CreditRefundAsync(
                    studentWallet,
                    enrollment.StudentProfileId,
                    enrollment.StudentProfile.UserId,
                    session.SessionPrice,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.RefundCredit,
                        ReferenceType: "SessionCancellation",
                        ReferenceId: session.Id,
                        Description: $"Hoàn tiền hủy buổi #{session.SessionNumber}",
                        Reason: trimmedReason),
                    cancellationToken);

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

                refundMessages = await _notifications.CreateAsync(new RefundCompletedNotice(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(session.SessionPrice),
                    refundTx.Id) { OccurredAt = now }, cancellationToken);
            }

            var messages = await _notifications.CreateAsync(new SessionCancelledNotice(
                session.Id,
                enrollment.Id,
                enrollment.StudentProfile.UserId,
                enrollment.TutorProfile.UserId,
                trimmedReason), cancellationToken);

            await _auditLogService.LogAsync(
                action: "SESSION_CANCELLED",
                entityName: "Session",
                entityId: session.Id.ToString(),
                userId: userId,
                oldValues: new { status = oldStatus.ToString() },
                newValues: new { status = "Cancelled", reason = trimmedReason, refundAmount = session.SessionPrice },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync([.. refundMessages, .. messages], cancellationToken);
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }

        return SessionMapper.ToDto(session);
    }
}
