using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Sessions.Payouts;

public interface ISessionPayoutService
{
    Task<int> ProcessDueSessionsAsync(CancellationToken cancellationToken);
}

public sealed class SessionPayoutService : ISessionPayoutService
{
    // Bounds one tick so a large backlog does not issue thousands of queries in a single cycle.
    private const int MaxSessionsPerTick = 50;
    private static readonly TimeSpan GraceDuration = TimeSpan.FromHours(12);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IClock _clock;
    private readonly ILogger<SessionPayoutService> _logger;

    public SessionPayoutService(
        IServiceScopeFactory scopeFactory,
        IClock clock,
        ILogger<SessionPayoutService> logger)
    {
        _scopeFactory = scopeFactory;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> ProcessDueSessionsAsync(CancellationToken cancellationToken)
    {
        var startedCount = await ProcessEndedSessionsAsync(cancellationToken);
        var paidOutCount = await ProcessExpiredGracePeriodsAsync(cancellationToken);
        return startedCount + paidOutCount;
    }

    /// <summary>
    /// Phase 1: Transition ended Scheduled sessions into the 12-hour AwaitingPayout grace window.
    /// Each session runs in an isolated scope and DB transaction to prevent partial failure spillover.
    /// </summary>
    private async Task<int> ProcessEndedSessionsAsync(CancellationToken cancellationToken)
    {
        List<Guid> endedSessionIds;
        using (var scanScope = _scopeFactory.CreateScope())
        {
            var scanContext = scanScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var scanNow = _clock.UtcNow;

            endedSessionIds = await scanContext.Sessions
                .AsNoTracking()
                .Where(s => s.Status == SessionStatus.Scheduled &&
                            s.EndAt.HasValue &&
                            s.EndAt.Value <= scanNow &&
                            s.GracePeriodStartedAt == null)
                .OrderBy(s => s.EndAt)
                .Select(s => s.Id)
                .Take(MaxSessionsPerTick)
                .ToListAsync(cancellationToken);
        }

        var count = 0;
        foreach (var sessionId in endedSessionIds)
        {
            // Cancellation also locks Sessions first. Re-read after taking the row lock
            // in an isolated scope so an enrollment refund cannot race a grace-period transition.
            using var sessionScope = _scopeFactory.CreateScope();
            var sessionContext = sessionScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var transactionLock = sessionScope.ServiceProvider.GetRequiredService<ITransactionLock>();

            await using var tx = await transactionLock.BeginTransactionAsync(sessionContext, cancellationToken);
            try
            {
                await transactionLock.LockRowAsync(
                    sessionContext,
                    $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {sessionId} FOR UPDATE",
                    cancellationToken);

                var session = await sessionContext.Sessions
                    .Where(s => s.Id == sessionId)
                    .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
                    .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile)
                    .FirstOrDefaultAsync(cancellationToken);

                // Read clock AFTER acquiring the row lock so boundary decisions reflect post-lock time.
                var now = _clock.UtcNow;

                if (session == null || !session.TryStartGracePeriod(now, GraceDuration))
                {
                    if (tx is not null) await tx.RollbackAsync(cancellationToken);
                    continue;
                }

                var studentUserId = session.Enrollment?.StudentProfile?.UserId ?? Guid.Empty;
                var tutorUserId = session.Enrollment?.TutorProfile?.UserId ?? Guid.Empty;
                var graceEndsAt = session.GracePeriodEndsAt!.Value;
                await ReminderSchedulingService.StartGracePeriodAsync(
                    sessionContext, session.Id, graceEndsAt, now, cancellationToken);

                var notifications = sessionScope.ServiceProvider.GetRequiredService<NotificationService>();
                var messages = await notifications.CreateAsync(new GracePeriodStartedNotice(
                    session.Id,
                    session.EnrollmentId,
                    studentUserId,
                    tutorUserId,
                    graceEndsAt), cancellationToken);

                await sessionContext.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);
                await notifications.SendAsync(messages, cancellationToken);
                count++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to start grace period for session {SessionId}", sessionId);
            }
        }

        return count;
    }

    /// <summary>
    /// Phase 2: Auto-complete sessions whose 12-hour grace window has elapsed (now >= GracePeriodEndsAt)
    /// and release net payout from Tutor PendingBalance to AvailableBalance.
    /// </summary>
    private async Task<int> ProcessExpiredGracePeriodsAsync(CancellationToken cancellationToken)
    {
        List<Guid> expiredSessionIds;
        using (var scanScope = _scopeFactory.CreateScope())
        {
            var scanContext = scanScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var scanNow = _clock.UtcNow;

            expiredSessionIds = await scanContext.Sessions
                .AsNoTracking()
                .Where(s => s.Status == SessionStatus.AwaitingPayout &&
                            s.GracePeriodEndsAt.HasValue &&
                            s.GracePeriodEndsAt.Value <= scanNow &&
                            !s.HasIssueReport &&
                            s.PayoutBlockedReason == null &&
                            !s.IsPayoutReleased)
                .OrderBy(s => s.GracePeriodEndsAt)
                .Select(s => s.Id)
                .Take(MaxSessionsPerTick)
                .ToListAsync(cancellationToken);
        }

        var count = 0;
        foreach (var sessionId in expiredSessionIds)
        {
            _logger.LogInformation("Auto-completing session {SessionId} after 12h grace period", sessionId);

            // A failed transaction must not leave tracked changes for the next session.
            using var sessionScope = _scopeFactory.CreateScope();
            var sessionContext = sessionScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var transactionLock = sessionScope.ServiceProvider.GetRequiredService<ITransactionLock>();
            var auditLogService = sessionScope.ServiceProvider.GetRequiredService<IAuditLogService>();

            await using var tx = await transactionLock.BeginTransactionAsync(sessionContext, cancellationToken);
            try
            {
                // Global lock order: Session -> Enrollment -> Wallet.
                // CreateDispute locks Sessions first; recheck under the same lock.
                await transactionLock.LockRowAsync(
                    sessionContext,
                    $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {sessionId} FOR UPDATE",
                    cancellationToken);
                await transactionLock.LockEnrollmentForSessionAsync(sessionContext, sessionId, cancellationToken);

                var session = await sessionContext.Sessions
                    .Where(s => s.Id == sessionId)
                    .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
                    .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile)
                    .Include(s => s.Enrollment).ThenInclude(e => e.Sessions)
                    .FirstOrDefaultAsync(cancellationToken);

                // Read clock AFTER acquiring locks; Payout runs when now >= GracePeriodEndsAt
                // (mutually exclusive with CreateDispute which requires now < GracePeriodEndsAt).
                var now = _clock.UtcNow;

                var eligible = session != null
                    && session.Status == SessionStatus.AwaitingPayout
                    && session.GracePeriodEndsAt.HasValue
                    && now >= session.GracePeriodEndsAt.Value
                    && !session.HasIssueReport
                    && !session.IsPayoutBlocked
                    && !session.IsPayoutReleased;

                var hasActiveDispute = session != null && await sessionContext.Disputes
                    .AsNoTracking()
                    .AnyAsync(d => d.SessionId == session.Id
                        && d.Status != DisputeStatus.Resolved
                        && d.Status != DisputeStatus.Dismissed, cancellationToken);

                if (!eligible || hasActiveDispute)
                {
                    if (tx is not null) await tx.RollbackAsync(cancellationToken);
                    continue;
                }

                await ReminderSchedulingService.CancelPendingAsync(sessionContext, [session!.Id], cancellationToken);
                var gross = session.SessionPrice;
                var commissionRate = session.Enrollment.PlatformFeeRate;
                var (commissionAmount, netPayout) = PlatformFeeCalculator.SplitGross(gross, commissionRate);

                await transactionLock.LockRowAsync(
                    sessionContext,
                    $"SELECT 1 FROM \"Wallets\" WHERE \"TutorProfileId\" = {session.Enrollment.TutorProfileId} FOR UPDATE",
                    cancellationToken);

                var wallet = await sessionContext.Wallets
                    .FirstOrDefaultAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId, cancellationToken);

                if (wallet == null || wallet.PendingBalance < gross)
                {
                    // Not transient: tutor wallet does not hold enough escrow for this session.
                    // Record PayoutBlockedReason + AuditLog atomically in this transaction BEFORE touching any balances
                    // so the session stops spinning on every tick and never masquerades as a student HasIssueReport.
                    var blockReason = wallet == null
                        ? $"Auto-payout blocked: tutor wallet missing for tutor profile {session.Enrollment.TutorProfileId} (required escrow {gross:F2} VND)."
                        : $"Auto-payout blocked: tutor pending balance ({wallet.PendingBalance:F2} VND) is below session price ({gross:F2} VND).";

                    session.BlockPayout(blockReason, now);

                    await auditLogService.LogAsync(
                        action: "SESSION_PAYOUT_BLOCKED",
                        entityName: nameof(Session),
                        entityId: session.Id.ToString(),
                        userId: null,
                        oldValues: new
                        {
                            PayoutBlockedReason = (string?)null,
                            PendingBalance = wallet?.PendingBalance
                        },
                        newValues: new
                        {
                            session.PayoutBlockedReason,
                            PendingBalance = wallet?.PendingBalance,
                            SessionPrice = gross,
                            session.Enrollment.TutorProfileId,
                            session.EnrollmentId
                        },
                        cancellationToken: cancellationToken);

                    await sessionContext.SaveChangesAsync(cancellationToken);
                    if (tx is not null) await tx.CommitAsync(cancellationToken);

                    _logger.LogWarning(
                        "Payout {Outcome} | SessionId={SessionId} insufficient pending balance",
                        "ManualReviewRequired", session.Id);
                    continue;
                }

                session.AutoComplete(now);
                session.Enrollment.RecordCompletedSession(session.Id, now);

                var escrowLedger = wallet.DebitPending(
                    gross,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.EscrowReleaseDebit,
                        ReferenceType: "Session",
                        ReferenceId: session.Id,
                        Description: $"Escrow release for Session #{session.SessionNumber} auto-payout"));

                var ledgerEntry = wallet.CreditAvailable(
                    netPayout,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.SessionPayoutCredit,
                        ReferenceType: "Session",
                        ReferenceId: session.Id,
                        Description: $"Auto-payout for Session #{session.SessionNumber}"));

                var payoutTx = Transaction.CreatePayout(
                    bookingId: session.Enrollment.BookingId,
                    sessionId: session.Id,
                    disputeId: null,
                    gross: gross,
                    feeRate: commissionRate,
                    feeAmount: commissionAmount,
                    netPayout: netPayout,
                    paymentGatewayRef: $"AutoPayout-{session.Id:N}",
                    now: now);

                sessionContext.Transactions.Add(payoutTx);
                sessionContext.WalletTransactions.Add(escrowLedger);
                sessionContext.WalletTransactions.Add(ledgerEntry);


                var notifications = sessionScope.ServiceProvider.GetRequiredService<NotificationService>();
                var messages = await notifications.CreateAsync(new SessionCompletedNotice(
                    session.Id,
                    session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId,
                    session.Enrollment.TutorProfile.UserId,
                    new MoneyDto(gross)), cancellationToken);

                var earnings = await notifications.CreateAsync(new EarningCreatedNotice(
                    session.Id,
                    session.Enrollment.TutorProfileId,
                    session.Enrollment.TutorProfile.UserId,
                    new MoneyDto(gross),
                    new MoneyDto(commissionAmount),
                    new MoneyDto(netPayout),
                    payoutTx.Id), cancellationToken);

                await sessionContext.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);
                await notifications.SendAsync([.. messages, .. earnings], cancellationToken);
                _logger.LogInformation("Payout {Outcome} | SessionId={SessionId} TransactionId={TransactionId}",
                    "Succeeded", session.Id, payoutTx.Id);
                count++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to auto-payout session {SessionId}", sessionId);
            }
        }

        return count;
    }
}
