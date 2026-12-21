using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// grace-period (pre-release) dispute settlement on real Postgres —
/// EscrowHold, partial refund from Pending escrow, and anti-chaining rule
/// anti-chaining enforcement inside SaveChangesAsync.
/// 12h-grace rule: post-release sessions are deemed accepted and cannot be disputed.
/// </summary>
public class DisputeFlowTests : IntegrationTestBase
{
    public DisputeFlowTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Guid AdminId, Guid StudentUserId, Session Session)> SetupPaidSessionAsync()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == bookingDto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        await activation.ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        var session = await Db.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile)
            .FirstAsync(s => s.Enrollment.BookingId == booking.Id && s.SessionNumber == 1);

        // Schedule in the past at domain level (availability is handler-level concern).
        session.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        session.TryStartGracePeriod(DateTime.UtcNow.AddHours(-2), TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();

        return (admin.Id, studentUser.Id, session);
    }

    [Fact]
    public async Task ReportingAnIssue_NotifiesEachParticipantOnce()
    {
        var (_, studentId, session) = await SetupPaidSessionAsync();
        var tutorId = session.Enrollment.TutorProfile.UserId;

        var dispute = await SendAsync(new CreateDisputeCommand(
            session.Id, DisputeReason.QualityIssue, "The session ended earlier than scheduled."));

        var notices = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == studentId || n.UserId == tutorId)
            .Where(n => n.Type == NotificationTypes.DisputeCreated || n.Type == "SessionIssueReported")
            .ToListAsync();

        notices.Select(n => n.UserId).Should().BeEquivalentTo(new[] { studentId, tutorId });
        notices.Should().OnlyContain(n => n.Type == NotificationTypes.DisputeCreated &&
            n.IsCritical && n.DeepLink == $"/app/disputes/{dispute.Id}");
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task GracePeriodDispute_PartialRefund_SettlesFromPendingEscrow()
    {
        // Arrange: session is inside its 12h grace window (pre-release, not paid out).
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();

        // Act: student disputes pre-release, admin grants partial refund of 100k on 300k gross.
        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "The tutor ended the session 20 minutes early, verified by chat log."));

        dispute.HoldType.Should().Be(FinancialHoldType.EscrowHold);

        // Q3: financial resolution requires at least one evidence.
        await SendAsync(new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "chat-screenshot.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }),
            FileSizeBytes: 12));

        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            DisputeId: dispute.Id,
            Decision: DisputeResolutionDecision.StudentWinsPartialRefund,
            CustomRefundAmount: 100_000m,
            AdminNotes: "Partially upheld with chat evidence."));

        // Assert: StudentRefund(100k) from Pending escrow; tutor keeps 200k gross
        // (fee 20k, net 180k). No post-release fee-reversal transaction exists.
        var refund = await Db.Transactions.AsNoTracking().FirstAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.StudentRefund);
        refund.Amount.Should().Be(100_000m);
        refund.Status.Should().Be(TransactionStatus.Succeeded);

        var reversals = await Db.Transactions.AsNoTracking().CountAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.PlatformFeeReversal);
        reversals.Should().Be(0);

        var payoutTx = await Db.Transactions.AsNoTracking().FirstAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        payoutTx.Amount.Should().Be(200_000m);
        payoutTx.PlatformFeeAmount.Should().Be(20_000m);
        payoutTx.PayoutAmount.Should().Be(180_000m);

        var enrollment = await Db.Enrollments.AsNoTracking().FirstAsync(e => e.BookingId == payoutTx.BookingId);
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == enrollment.TutorProfileId);
        // 1,000,000 seeded + 180,000 tutor net = 1,180,000.
        wallet.AvailableBalance.Should().Be(1_180_000m);

        var studentWallet = await Db.Wallets.AsNoTracking()
            .FirstAsync(w => w.UserId == studentUserId && w.StudentProfileId != null);
        studentWallet.AvailableBalance.Should().Be(100_000m);

        var refundLedger = await Db.WalletTransactions.AsNoTracking().SingleAsync(t =>
            t.WalletId == studentWallet.Id && t.ReferenceId == dispute.Id);
        refundLedger.Amount.Should().Be(100_000m);
        refundLedger.BalanceBefore.Should().Be(0m);
        refundLedger.BalanceAfter.Should().Be(100_000m);

        var completed = await Db.Sessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
        completed.Status.Should().Be(SessionStatus.Completed);
        completed.IsPayoutReleased.Should().BeTrue();
    }

    [Fact]
    public async Task DuplicateActiveDispute_ThrowsConflict()
    {
        // Arrange
        var (_, studentUserId, session) = await SetupPaidSessionAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "First dispute with sufficient description length."));

        // Act
        var act = () => SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "Second dispute with sufficient description length."));

        // Assert
        await act.Should().ThrowAsync<TutorHub.Application.Common.Exceptions.ConflictException>();
    }

    [Fact]
    public async Task ChainedAdjustment_ThrowsInsideSaveChanges()
    {
        // Arrange: a settled payout + a first-level refund adjustment.
        // BookingId must reference a real booking (FK).
        var (_, _, session) = await SetupPaidSessionAsync();
        var bookingId = (await Db.Enrollments.AsNoTracking()
            .FirstAsync(e => e.Id == session.EnrollmentId)).BookingId;
        var now = DateTime.UtcNow;
        var payoutTx = Transaction.CreatePayout(
            bookingId: bookingId,
            sessionId: session.Id,
            disputeId: null,
            gross: 300_000m,
            feeRate: 0.10m,
            feeAmount: 30_000m,
            netPayout: 270_000m,
            paymentGatewayRef: $"DisputeChainPayout-{Guid.NewGuid():N}",
            now: now);
        var firstRefund = Transaction.CreateRefund(
            bookingId: payoutTx.BookingId,
            sessionId: session.Id,
            disputeId: null,
            originalPayout: payoutTx,
            amount: 50_000m,
            paymentGatewayRef: $"DisputeChainRefund1-{Guid.NewGuid():N}",
            description: "First refund",
            now: now);
        Db.Transactions.AddRange(payoutTx, firstRefund);
        await Db.SaveChangesAsync();

        // Act & Assert: Domain factory forbids chaining a second adjustment onto a refund.
        var domainAct = () => Transaction.CreateRefund(
            bookingId: payoutTx.BookingId,
            sessionId: session.Id,
            disputeId: null,
            originalPayout: firstRefund,
            amount: 10_000m,
            paymentGatewayRef: $"DisputeChainRefund2-{Guid.NewGuid():N}",
            description: "Invalid chained refund",
            now: now);
        domainAct.Should().Throw<ArgumentException>()
            .WithMessage("*original payout transaction*");

        // Defense-in-depth: AppDbContext in-memory guard also blocks EF bypass.
        var chained = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = payoutTx.BookingId,
            SessionId = session.Id,
            Amount = 10_000m,
            Type = TransactionType.StudentRefund,
            Status = TransactionStatus.Pending,
            CreatedAt = now
        };
        Db.Transactions.Add(chained);
        Db.Entry(chained).Property(nameof(Transaction.RelatedTransactionId)).CurrentValue = firstRefund.Id;

        var act = () => Db.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ConcurrentDisputeFiling_ForSameSession_AllowsExactlyOneAndRejectsSecondWithConflict()
    {
        var (_, studentUserId, session) = await SetupPaidSessionAsync();
        var tutorUserId = (await Db.Enrollments.AsNoTracking()
            .Include(e => e.TutorProfile)
            .SingleAsync(e => e.Id == session.EnrollmentId)).TutorProfile.UserId;

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        async Task<bool> TryFileAsync(Guid actorId, UserRole role, string desc)
        {
            using var scope = scopeFactory.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(actorId, role);
            var handler = new CreateDisputeCommandHandler(
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                scope.ServiceProvider.GetRequiredService<IClock>(),
                actor,
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, desc), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(
            TryFileAsync(studentUserId, UserRole.Student, "Student concurrent dispute filing for the same session."),
            TryFileAsync(tutorUserId, UserRole.Tutor, "Tutor concurrent dispute filing for the same session."));

        results.Count(x => x).Should().Be(1);
        results.Count(x => !x).Should().Be(1);
        (await Db.Disputes.AsNoTracking().CountAsync(d => d.SessionId == session.Id)).Should().Be(1);
    }

    [Fact]
    public async Task AdminMoveUnderReview_WritesAuditLog_AndXminConflictMapsTo409()
    {
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();
        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            session.Id, DisputeReason.QualityIssue, "Dispute filed to verify UnderReview audit and xmin concurrency."));

        SetCurrentUser(adminId, UserRole.Admin);
        var moved = await SendAsync(new AdminMoveDisputeUnderReviewCommand(dispute.Id));
        moved.Status.Should().Be(DisputeStatus.UnderReview);

        var audit = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityName == "Dispute" && a.EntityId == dispute.Id.ToString() && a.Action == "DisputeMovedUnderReview");
        audit.UserId.Should().Be(adminId);

        // Verify PostgreSQL xmin optimistic concurrency raises DbUpdateConcurrencyException on stale entity update
        // AND GlobalExceptionHandler maps DbUpdateConcurrencyException to HTTP 409 Conflict.
        using var scopeA = Factory.Services.CreateScope();
        using var scopeB = Factory.Services.CreateScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();

        var dA = await dbA.Disputes.SingleAsync(d => d.Id == dispute.Id);
        var dB = await dbB.Disputes.SingleAsync(d => d.Id == dispute.Id);

        dA.DismissByAdmin(adminId, "Admin A closed first.", DateTime.UtcNow);
        await dbA.SaveChangesAsync();

        dB.DismissByAdmin(adminId, "Admin B stale write.", DateTime.UtcNow.AddSeconds(1));
        var staleSave = () => dbB.SaveChangesAsync();
        await staleSave.Should().ThrowAsync<DbUpdateConcurrencyException>();

        // Verify GlobalExceptionHandler maps DbUpdateConcurrencyException -> 409 Conflict.
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();
        var exceptionHandler = Scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Diagnostics.IExceptionHandler>();
        var handled = await exceptionHandler.TryHandleAsync(httpContext, new DbUpdateConcurrencyException("stale xmin"), CancellationToken.None);
        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict);
    }
}
