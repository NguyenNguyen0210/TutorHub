using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.Common;

public sealed record EnrollmentCancellationRequest(
    Guid EnrollmentId,
    Guid ActorUserId,
    CancelledBy CancelledBy,
    string Reason);

public interface IEnrollmentCancellationService
{
    Task<EnrollmentDto> CancelAsync(EnrollmentCancellationRequest request, CancellationToken cancellationToken);
}

public sealed class EnrollmentCancellationService : IEnrollmentCancellationService
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IStudentWalletService _studentWalletService;
    private readonly SessionSchedulePolicy _policy;
    private readonly ITransactionLock _transactionLock;

    public EnrollmentCancellationService(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IStudentWalletService studentWalletService,
        SessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _studentWalletService = studentWalletService;
        _policy = policy;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<EnrollmentDto> CancelAsync(EnrollmentCancellationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ActorUserId == Guid.Empty)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var (
            referenceType,
            auditAction,
            escrowDebitDescription,
            studentRefundDescription,
            transactionDescription,
            activeDisputeConflictMessage) = request.CancelledBy switch
        {
            CancelledBy.Student => (
                "EnrollmentCancellation",
                "ENROLLMENT_CANCELLED",
                "Hoàn học phí tạm giữ khi học viên hủy khóa học",
                "Hoàn tiền hủy khóa học",
                "Student-cancelled enrollment refund",
                "Cannot cancel enrollment while sessions have active disputes. Please resolve all disputes first."),
            CancelledBy.Tutor => (
                "TutorCannotContinueCancellation",
                "ENROLLMENT_TUTOR_CANNOT_CONTINUE",
                "Hoàn học phí tạm giữ do gia sư ngừng giảng dạy",
                "Hoàn tiền do gia sư không thể tiếp tục",
                "Tutor-cannot-continue enrollment refund",
                "Cannot discontinue an enrollment with active disputes. Resolve the disputes first."),
            CancelledBy.Admin => (
                "AdminEnrollmentCancellation",
                "ENROLLMENT_ADMIN_CANCELLED",
                "Admin hoàn học phí tạm giữ khi hủy khóa học",
                "Admin hủy khóa học — hoàn học phí",
                "Admin-cancelled enrollment refund",
                "Cannot cancel enrollment while sessions have active disputes. Please resolve all disputes first."),
            _ => throw new ArgumentOutOfRangeException(
                nameof(request),
                request.CancelledBy,
                "Only Student, Tutor, or Admin enrollment cancellations are supported.")
        };

        // Verify Admin privilege before opening locks or bypassing global query filters.
        var isAdmin = request.CancelledBy == CancelledBy.Admin;
        if (isAdmin &&
            (!_currentUserService.IsAuthenticated ||
             _currentUserService.Role != UserRole.Admin ||
             _currentUserService.UserId != request.ActorUserId))
        {
            throw new ForbiddenException("Only administrators have permission to perform administrative enrollment cancellation.");
        }

        var trimmedReason = request.Reason?.Trim() ?? string.Empty;

        // Lock order: Sessions (ORDER BY Id) -> Enrollment -> Wallets (ORDER BY Id).
        await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Sessions\" WHERE \"EnrollmentId\" = {request.EnrollmentId} ORDER BY \"Id\" FOR UPDATE", cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Enrollments\" WHERE \"Id\" = {request.EnrollmentId} FOR UPDATE", cancellationToken);

        IQueryable<Enrollment> query = isAdmin
            ? _context.Enrollments.IgnoreQueryFilters()
            : _context.Enrollments;

        var enrollment = await query
            .Include(e => e.StudentProfile).ThenInclude(s => s.User)
            .Include(e => e.TutorProfile).ThenInclude(t => t.User)
            .Include(e => e.Subject)
            .Include(e => e.Service)
            .Include(e => e.Sessions)
            .FirstOrDefaultAsync(e => e.Id == request.EnrollmentId, cancellationToken);

        if (enrollment == null)
        {
            throw new NotFoundException("Enrollment", request.EnrollmentId);
        }

        // 1. Actor-specific authorization & enrollment status validation after acquiring row locks.
        switch (request.CancelledBy)
        {
            case CancelledBy.Student:
                if (enrollment.StudentProfile.UserId != request.ActorUserId)
                {
                    throw new ForbiddenException("You are not authorized to cancel this enrollment.");
                }

                if (enrollment.Status != EnrollmentStatus.Active)
                {
                    throw new ConflictException($"Cannot cancel an enrollment in '{enrollment.Status}' status. Only Active enrollments can be cancelled.");
                }
                break;

            case CancelledBy.Tutor:
                if (enrollment.TutorProfile.UserId != request.ActorUserId)
                {
                    throw new ForbiddenException("Only the assigned tutor can report inability to continue.");
                }

                if (enrollment.Status != EnrollmentStatus.Active)
                {
                    throw new ConflictException($"Cannot discontinue an enrollment in '{enrollment.Status}' status. Only Active enrollments can be discontinued.");
                }
                break;

            case CancelledBy.Admin:
                if (enrollment.Status == EnrollmentStatus.Completed)
                {
                    throw new ConflictException("Cannot cancel an enrollment that is already completed.");
                }

                if (enrollment.Status == EnrollmentStatus.Cancelled)
                {
                    throw new ConflictException("Enrollment is already cancelled.");
                }
                break;
        }

        // 2. Consistent active-dispute guard across all sessions of the enrollment.
        var allSessionIds = enrollment.Sessions.Select(s => s.Id).ToList();
        if (allSessionIds.Count > 0)
        {
            var hasActiveDispute = await _context.Disputes
                .AsNoTracking()
                .AnyAsync(d => allSessionIds.Contains(d.SessionId)
                    && d.Status != DisputeStatus.Resolved
                    && d.Status != DisputeStatus.Dismissed, cancellationToken);

            if (hasActiveDispute)
            {
                throw new ConflictException(activeDisputeConflictMessage);
            }
        }

        if (enrollment.Sessions.Any(s => s.Status == SessionStatus.AwaitingPayout))
        {
            throw new ConflictException(
                "Cannot cancel enrollment while sessions are in the 12-hour grace period. Resolve or wait for those sessions first.");
        }

        // 3. Validate-Before-Mutate: if any session has already started, let Domain Enrollment.Cancel()
        // enforce the started-session boundary (409 Conflict via GlobalExceptionHandler); otherwise
        // enforce minimum notice for Student cancellation (400 BadRequest) before mutating any state.
        var now = _clock.UtcNow;
        var oldStatus = enrollment.Status.ToString();
        var cancellableSessions = enrollment.Sessions
            .Where(s => s.Status != SessionStatus.Completed && s.Status != SessionStatus.Cancelled)
            .ToList();

        if (request.CancelledBy == CancelledBy.Student)
        {
            var hasStartedSession = cancellableSessions.Any(s =>
                s.Status == SessionStatus.Scheduled && s.StartAt.HasValue && s.StartAt.Value <= now);

            if (!hasStartedSession)
            {
                foreach (var session in cancellableSessions)
                {
                    if (session.Status == SessionStatus.Scheduled &&
                        session.StartAt is { } startAt &&
                        session.EndAt is { } endAt)
                    {
                        _policy.RequireMinimumNotice(startAt, endAt, "cancelled");
                    }
                }
            }
        }

        var refundAmount = enrollment.Cancel(trimmedReason, request.CancelledBy, now);
        await ReminderSchedulingService.CancelPendingAsync(_context, allSessionIds, cancellationToken);

        // 4. Financial Escrow Adjustment & Direct Student-Wallet Refund inside the same transaction.
        try
        {
            IReadOnlyList<NotificationMessage> refundMessages = [];
            if (refundAmount > 0)
            {
                // Ensure the student wallet row exists BEFORE acquiring the first wallet lock so both
                // wallets are locked together in a single ORDER BY "Id" FOR UPDATE pass.
                await _studentWalletService.EnsureWalletExistsAsync(
                    enrollment.StudentProfileId, enrollment.StudentProfile.UserId, now, cancellationToken);

                var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(
                    _context, _transactionLock, enrollment.TutorProfile.UserId, enrollment.StudentProfile.UserId, cancellationToken);

                var tutorWallet = lockedWallets.FirstOrDefault(w => w.UserId == enrollment.TutorProfile.UserId);

                if (tutorWallet == null)
                {
                    throw new InvalidOperationException(
                        $"Financial invariant violated: Tutor wallet not found for escrow debit during {referenceType}.");
                }

                if (tutorWallet.TutorProfileId.HasValue && tutorWallet.TutorProfileId.Value != enrollment.TutorProfileId)
                {
                    throw new InvalidOperationException(
                        $"Locked tutor wallet '{tutorWallet.Id}' does not belong to TutorProfile '{enrollment.TutorProfileId}' (User '{enrollment.TutorProfile.UserId}').");
                }

                if (tutorWallet.TutorProfileId is null)
                {
                    tutorWallet.TutorProfileId = enrollment.TutorProfileId;
                }

                var escrowLedger = tutorWallet.DebitPending(
                    refundAmount,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.EscrowReleaseDebit,
                        ReferenceType: referenceType,
                        ReferenceId: enrollment.Id,
                        Description: escrowDebitDescription,
                        Reason: trimmedReason,
                        CreatedByUserId: request.ActorUserId));
                _context.WalletTransactions.Add(escrowLedger);

                var studentWallet = lockedWallets.FirstOrDefault(w => w.UserId == enrollment.StudentProfile.UserId);

                await _studentWalletService.CreditRefundAsync(
                    studentWallet,
                    enrollment.StudentProfileId,
                    enrollment.StudentProfile.UserId,
                    refundAmount,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.RefundCredit,
                        ReferenceType: referenceType,
                        ReferenceId: enrollment.Id,
                        Description: studentRefundDescription,
                        Reason: trimmedReason),
                    cancellationToken);

                var refundTx = Transaction.CreateRefund(
                    bookingId: enrollment.BookingId,
                    sessionId: null,
                    disputeId: null,
                    originalPayout: null,
                    amount: refundAmount,
                    paymentGatewayRef: $"WalletRefund-{enrollment.Id:N}",
                    description: transactionDescription,
                    now: now);
                refundTx.Status = TransactionStatus.Succeeded;
                refundTx.RefundedAt = now;
                refundTx.SettlementRequired = false;
                _context.Transactions.Add(refundTx);

                refundMessages = await _notifications.CreateAsync(new RefundCompletedNotice(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(refundAmount),
                    refundTx.Id) { OccurredAt = now }, cancellationToken);
            }

            await _auditLogService.LogAsync(
                action: auditAction,
                entityName: "Enrollment",
                entityId: enrollment.Id.ToString(),
                userId: request.ActorUserId,
                oldValues: new { status = oldStatus },
                newValues: new { status = "Cancelled", reason = trimmedReason, refundAmount },
                cancellationToken: cancellationToken);

            var messages = await _notifications.CreateAsync(new EnrollmentCancelledNotice(
                enrollment.Id,
                enrollment.StudentProfile.UserId,
                enrollment.TutorProfile.UserId,
                request.ActorUserId,
                trimmedReason), cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync([.. refundMessages, .. messages], cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }

        return EnrollmentMapper.ToDto(enrollment, enrollment.Subject?.Name);
    }
}
