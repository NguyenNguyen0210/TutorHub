using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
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

namespace TutorHub.Application.Features.Enrollments.Common;

public sealed record EnrollmentCancellationRequest(
    Guid EnrollmentId,
    Guid ActorUserId,
    CancelledBy CancelledBy,
    string Reason,
    bool EnforceMinimumNotice,
    bool IgnoreQueryFilters,
    string ReferenceType,
    string AuditAction,
    string EscrowDebitDescription,
    string StudentRefundDescription,
    string TransactionDescription,
    string ActiveDisputeConflictMessage,
    Action<Enrollment> ValidateAuthorizationAndStatus);

public interface IEnrollmentCancellationService
{
    Task<EnrollmentDto> CancelAsync(EnrollmentCancellationRequest request, CancellationToken cancellationToken);
}

public sealed class EnrollmentCancellationService : IEnrollmentCancellationService
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly IStudentWalletService _studentWalletService;
    private readonly ISessionSchedulePolicy _policy;
    private readonly ITransactionLock _transactionLock;

    public EnrollmentCancellationService(
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        IStudentWalletService studentWalletService,
        ISessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _studentWalletService = studentWalletService;
        _policy = policy;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<EnrollmentDto> CancelAsync(EnrollmentCancellationRequest request, CancellationToken cancellationToken)
    {
        var trimmedReason = request.Reason?.Trim() ?? string.Empty;

        // Lock order: Sessions (ORDER BY Id) -> Enrollment -> Wallets (ORDER BY Id).
        await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Sessions\" WHERE \"EnrollmentId\" = {request.EnrollmentId} ORDER BY \"Id\" FOR UPDATE", cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Enrollments\" WHERE \"Id\" = {request.EnrollmentId} FOR UPDATE", cancellationToken);

        IQueryable<Enrollment> query = _context.Enrollments;
        if (request.IgnoreQueryFilters)
        {
            query = query.IgnoreQueryFilters();
        }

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

        // 1. Actor-specific authorization & enrollment status validation.
        request.ValidateAuthorizationAndStatus(enrollment);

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
                throw new ConflictException(request.ActiveDisputeConflictMessage);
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

        if (request.EnforceMinimumNotice)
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

        // 4. Financial Escrow Adjustment & Direct Student-Wallet Refund inside the same transaction.
        try
        {
            if (refundAmount > 0)
            {
                var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(
                    _context, _transactionLock, enrollment.TutorProfile.UserId, enrollment.StudentProfile.UserId, cancellationToken);

                var tutorWallet = lockedWallets.FirstOrDefault(w =>
                    w.UserId == enrollment.TutorProfile.UserId || w.TutorProfileId == enrollment.TutorProfileId);

                if (tutorWallet == null)
                {
                    throw new InvalidOperationException(
                        $"Financial invariant violated: Tutor wallet not found for escrow debit during {request.ReferenceType}.");
                }

                var escrowLedger = tutorWallet.DebitPending(
                    refundAmount,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.EscrowReleaseDebit,
                        ReferenceType: request.ReferenceType,
                        ReferenceId: enrollment.Id,
                        Description: request.EscrowDebitDescription,
                        Reason: trimmedReason,
                        CreatedByUserId: request.ActorUserId));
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
                    refundAmount,
                    request.ReferenceType,
                    enrollment.Id,
                    request.StudentRefundDescription,
                    now,
                    reason: trimmedReason,
                    cancellationToken: cancellationToken);

                var refundTx = Transaction.CreateRefund(
                    bookingId: enrollment.BookingId,
                    sessionId: null,
                    disputeId: null,
                    originalPayout: null,
                    amount: refundAmount,
                    paymentGatewayRef: $"WalletRefund-{enrollment.Id:N}",
                    description: request.TransactionDescription,
                    now: now);
                refundTx.Status = TransactionStatus.Succeeded;
                refundTx.RefundedAt = now;
                refundTx.SettlementRequired = false;
                _context.Transactions.Add(refundTx);

                _context.AddOutboxMessage(new RefundCreatedEvent(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(refundAmount),
                    refundTx.Id,
                    Guid.NewGuid(),
                    1,
                    now));

                _context.AddOutboxMessage(new RefundCompletedEvent(
                    enrollment.Id,
                    enrollment.StudentProfile.UserId,
                    new MoneyDto(refundAmount),
                    refundTx.Id,
                    Guid.NewGuid(),
                    1,
                    now));
            }

            await _auditLogService.LogAsync(
                action: request.AuditAction,
                entityName: "Enrollment",
                entityId: enrollment.Id.ToString(),
                userId: request.ActorUserId,
                oldValues: new { status = oldStatus },
                newValues: new { status = "Cancelled", reason = trimmedReason, refundAmount },
                cancellationToken: cancellationToken);

            _context.AddOutboxMessage(new EnrollmentCancelledEvent(
                enrollment.Id,
                enrollment.StudentProfile.UserId,
                enrollment.TutorProfile.UserId,
                request.ActorUserId,
                trimmedReason));

            // Cancel all pending 24h reminders in a single batch ExecuteUpdateAsync inside this transaction.
            var cancelledSessionIds = enrollment.Sessions
                .Where(s => s.Status == SessionStatus.Cancelled)
                .Select(s => s.Id)
                .ToList();
            await _context.CancelPendingOutboxMessagesAsync(cancelledSessionIds, BusinessEventTypes.SessionReminderDue, cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }

        return EnrollmentMapper.ToDto(enrollment, enrollment.Subject?.Name);
    }
}
