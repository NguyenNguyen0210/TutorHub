using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Disputes.AdminResolveDispute;

public class AdminResolveDisputeCommandHandler : IRequestHandler<AdminResolveDisputeCommand, DisputeDto>
{
    private readonly NotificationService _notifications;
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IStudentWalletService _studentWalletService;

    public AdminResolveDisputeCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IStudentWalletService studentWalletService,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _studentWalletService = studentWalletService;
    }

    public async Task<DisputeDto> Handle(AdminResolveDisputeCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var dispute = await LoadAndLockDisputeAsync(request.DisputeId, cancellationToken);
            var previousStatus = dispute.Status;
            var session = dispute.Session;
            var enrollment = session.Enrollment;
            var now = _clock.UtcNow;

            ValidateResolution(dispute, session, request);

            IReadOnlyList<NotificationMessage> refundMessages = [];
            if (request.Decision == DisputeResolutionDecision.DismissedNoFinancialChange)
            {
                DismissDispute(dispute, session, adminId, request.AdminNotes, now);
            }
            else
            {
                refundMessages = await ResolveFinanciallyAsync(dispute, session, enrollment, request, adminId, now, cancellationToken);
            }

            var resolution = await RecordResolutionAsync(dispute, enrollment, previousStatus, request, adminId, cancellationToken);

            if (_context.CurrentRequest is { } intent) intent.ResultId = dispute.Id;
            await _context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync([.. refundMessages, .. resolution], cancellationToken);

            return MapToDto(dispute, session);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<Dispute> LoadAndLockDisputeAsync(Guid disputeId, CancellationToken cancellationToken)
    {
        // Global lock order: Session -> Enrollment -> Dispute (-> Wallet when financial).
        var sessionId = await _context.Disputes.AsNoTracking()
            .Where(d => d.Id == disputeId)
            .Select(d => (Guid?)d.SessionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(Dispute), disputeId);

        var lockedSession = await _context.Sessions
            .FromSqlInterpolated($"SELECT * FROM \"Sessions\" WHERE \"Id\" = {sessionId} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(Session), sessionId);

        await _transactionLock.LockEnrollmentForSessionAsync(_context, lockedSession.Id, cancellationToken);

        // Separate SELECT 1 ... FOR UPDATE because Disputes xmin breaks FromSql+Include on Npgsql.
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"Disputes\" WHERE \"Id\" = {disputeId} FOR UPDATE",
            cancellationToken);

        // Load full Enrollment.Sessions so EvaluateCompletion sees every sibling session.
        return await _context.Disputes
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.Sessions)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.StudentProfile).ThenInclude(sp => sp.User)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(tp => tp.User)
            .Include(d => d.InitiatorUser)
            .Include(d => d.RespondentUser)
            .Include(d => d.Evidences)
            .FirstOrDefaultAsync(d => d.Id == disputeId, cancellationToken)
            ?? throw new NotFoundException(nameof(Dispute), disputeId);
    }

    private static void ValidateResolution(Dispute dispute, Session session, AdminResolveDisputeCommand request)
    {
        if (!dispute.CanResolve())
        {
            throw new ConflictException($"Dispute is already closed in status '{dispute.Status}'.");
        }

        // Anti-spam guard (Q3): financial resolutions require at least one uploaded evidence.
        if (request.Decision != DisputeResolutionDecision.DismissedNoFinancialChange &&
            (dispute.Evidences == null || dispute.Evidences.Count == 0))
        {
            throw new ConflictException("Cannot resolve a dispute with financial consequences before at least one evidence is uploaded.");
        }

        // Pre-release only: a session that already exited AwaitingPayout or released payout cannot be resolved.
        if (session.Status != SessionStatus.AwaitingPayout || session.IsPayoutReleased)
        {
            throw new ConflictException("The session is no longer awaiting payout and its dispute cannot be resolved financially.");
        }
    }

    private static void DismissDispute(Dispute dispute, Session session, Guid adminId, string adminNotes, DateTime now)
    {
        // Dismissal requires no wallet lock: clearing the issue report lets normal auto-payout resume.
        session.ClearIssueReport(now);
        dispute.DismissByAdmin(adminId, adminNotes, now);
        dispute.ReleaseFinancialHold(adminId, now);
    }

    private async Task<IReadOnlyList<NotificationMessage>> ResolveFinanciallyAsync(
        Dispute dispute,
        Session session,
        Enrollment enrollment,
        AdminResolveDisputeCommand request,
        Guid adminId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var gross = session.SessionPrice;
        var feeRate = enrollment.PlatformFeeRate;

        DisputeAllocation allocation;
        try
        {
            allocation = DisputeFinancialCalculator.CalculateAllocation(
                gross,
                feeRate,
                request.Decision,
                request.CustomRefundAmount);
        }
        catch (ArgumentException ex)
        {
            throw new BadRequestException(ex.Message);
        }

        // Lock only the wallets actually mutated by this verdict in deterministic ORDER BY Id order:
        // TutorWins locks only Tutor wallet (never creating/locking student wallet); refund verdicts
        // pre-provision the student wallet before locking both wallets together in one ordered pass.
        var lockStudentWallet = allocation.StudentRefund > 0;
        if (lockStudentWallet)
        {
            await _studentWalletService.EnsureWalletExistsAsync(
                enrollment.StudentProfileId,
                enrollment.StudentProfile.UserId,
                now,
                cancellationToken);
        }

        var secondUserIdToLock = lockStudentWallet
            ? enrollment.StudentProfile.UserId
            : enrollment.TutorProfile.UserId;
        var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(
            _context,
            _transactionLock,
            enrollment.TutorProfile.UserId,
            secondUserIdToLock,
            cancellationToken);

        var tutorWallet = lockedWallets.FirstOrDefault(w => w.UserId == enrollment.TutorProfile.UserId)
            ?? throw new NotFoundException(nameof(Wallet), enrollment.TutorProfileId);

        if (tutorWallet.TutorProfileId.HasValue && tutorWallet.TutorProfileId.Value != enrollment.TutorProfileId)
        {
            throw new InvalidOperationException(
                $"Locked tutor wallet '{tutorWallet.Id}' does not belong to TutorProfile '{enrollment.TutorProfileId}' (User '{enrollment.TutorProfile.UserId}').");
        }

        if (tutorWallet.TutorProfileId is null)
        {
            tutorWallet.TutorProfileId = enrollment.TutorProfileId;
        }

        var lockedStudentWallet = lockStudentWallet
            ? lockedWallets.FirstOrDefault(w => w.UserId == enrollment.StudentProfile.UserId)
            : null;

        // Remove the session's gross slice from Pending escrow before crediting either party.
        if (allocation.StudentRefund > 0 || allocation.TutorGross > 0)
        {
            var escrowLedger = tutorWallet.DebitPending(
                gross,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.EscrowReleaseDebit,
                    ReferenceType: "Dispute",
                    ReferenceId: dispute.Id,
                    Description: $"Escrow release for dispute resolution on Session #{session.SessionNumber}",
                    CreatedByUserId: adminId,
                    DisputeId: dispute.Id));
            _context.WalletTransactions.Add(escrowLedger);
        }

        // Record payout Transaction whenever TutorGross > 0 (even if PlatformFee consumes 100% due to rounding),
        // and credit Tutor AvailableBalance only when TutorNet > 0.
        if (allocation.TutorGross > 0)
        {
            var payoutTx = Transaction.CreatePayout(
                bookingId: enrollment.BookingId,
                sessionId: session.Id,
                disputeId: dispute.Id,
                gross: allocation.TutorGross,
                feeRate: feeRate,
                feeAmount: allocation.PlatformFee,
                netPayout: allocation.TutorNet,
                paymentGatewayRef: $"DisputeEscrowRelease-{session.Id:N}",
                now: now);
            _context.Transactions.Add(payoutTx);
        }

        if (allocation.TutorNet > 0)
        {
            var tutorLedger = tutorWallet.CreditAvailable(
                allocation.TutorNet,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.SessionPayoutCredit,
                    ReferenceType: "Dispute",
                    ReferenceId: dispute.Id,
                    Description: $"Dispute resolution payout for Session #{session.SessionNumber}",
                    CreatedByUserId: adminId,
                    DisputeId: dispute.Id));
            _context.WalletTransactions.Add(tutorLedger);
        }

        IReadOnlyList<NotificationMessage> refundMessages = [];
        if (allocation.StudentRefund > 0)
        {
            await _studentWalletService.CreditRefundAsync(
                lockedStudentWallet,
                enrollment.StudentProfileId,
                enrollment.StudentProfile.UserId,
                allocation.StudentRefund,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.RefundCredit,
                    ReferenceType: "DisputeResolution",
                    ReferenceId: dispute.Id,
                    Description: $"Hoàn tiền giải quyết tranh chấp Buổi #{session.SessionNumber}",
                    Reason: null,
                    CreatedByUserId: adminId,
                    DisputeId: dispute.Id),
                cancellationToken);

            var refundTx = Transaction.CreateRefund(
                bookingId: enrollment.BookingId,
                sessionId: session.Id,
                disputeId: dispute.Id,
                originalPayout: null,
                amount: allocation.StudentRefund,
                paymentGatewayRef: $"DisputeEscrowRefund-{dispute.Id:N}",
                description: $"Pre-release escrow refund for Session #{session.SessionNumber}",
                now: now);
            refundTx.Status = TransactionStatus.Succeeded;
            refundTx.RefundedAt = now;
            refundTx.SettlementRequired = false;
            _context.Transactions.Add(refundTx);

            refundMessages = await _notifications.CreateAsync(new RefundCompletedNotice(
                enrollment.Id,
                enrollment.StudentProfile.UserId,
                new MoneyDto(allocation.StudentRefund),
                refundTx.Id) { OccurredAt = now }, cancellationToken);
        }

        session.CompleteByAdmin(adminId, request.AdminNotes, "DisputeAdminResolution", now, releasePayout: allocation.TutorGross > 0);
        await ReminderSchedulingService.CancelPendingAsync(_context, [session.Id], cancellationToken);
        enrollment.EvaluateCompletion(now);

        dispute.ResolveByAdmin(adminId, request.Decision, request.AdminNotes, now, affectsFinancial: true);
        dispute.ReleaseFinancialHold(adminId, now);
        return refundMessages;
    }

    private async Task<IReadOnlyList<NotificationMessage>> RecordResolutionAsync(
        Dispute dispute,
        Enrollment enrollment,
        DisputeStatus previousStatus,
        AdminResolveDisputeCommand request,
        Guid adminId,
        CancellationToken cancellationToken)
    {
        var messages = await _notifications.CreateAsync(new DisputeResolvedNotice(
            dispute.Id,
            enrollment.Id,
            enrollment.StudentProfile.UserId,
            enrollment.TutorProfile.UserId,
            request.Decision.ToString()), cancellationToken);

        await _auditLogService.LogAsync(
            action: "DisputeResolved",
            entityName: "Dispute",
            entityId: dispute.Id.ToString(),
            userId: adminId,
            oldValues: new { Status = previousStatus.ToString() },
            newValues: new { Status = dispute.Status.ToString(), Decision = request.Decision.ToString(), request.AdminNotes },
            cancellationToken: cancellationToken);
        return messages;
    }

    private static DisputeDto MapToDto(Dispute dispute, Session session)
    {
        return new DisputeDto
        {
            Id = dispute.Id,
            SessionId = session.Id,
            SessionNumber = session.SessionNumber,
            EnrollmentId = session.EnrollmentId,
            InitiatorUserId = dispute.InitiatorUserId,
            InitiatorName = dispute.InitiatorUser?.FullName ?? "Unknown",
            RespondentUserId = dispute.RespondentUserId,
            RespondentName = dispute.RespondentUser?.FullName ?? "Unknown",
            Reason = dispute.Reason,
            Description = dispute.Description,
            Status = dispute.Status,
            ResolutionDecision = dispute.ResolutionDecision,
            AdminNotes = dispute.AdminNotes,
            ResolvedByAdminId = dispute.ResolvedByAdminId,
            ResolvedAt = dispute.ResolvedAt,
            HeldAmount = dispute.HeldAmount,
            HoldType = dispute.HoldType,
            HoldStatus = dispute.HoldStatus,
            HeldAt = dispute.HeldAt,
            CreatedAt = dispute.CreatedAt
        };
    }
}
