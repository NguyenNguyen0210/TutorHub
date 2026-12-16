using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Sessions.Payouts;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.BackgroundJobs;

namespace TutorHub.Api.IntegrationTests;

public class AutoPayoutIsolationTests : IntegrationTestBase
{
    public AutoPayoutIsolationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private sealed class MutableClock(DateTime initialUtc) : IClock
    {
        public DateTime UtcNow { get; set; } = initialUtc;
    }

    private async Task<(User StudentUser, User TutorUser, TutorProfile Tutor, User Admin, Booking Booking, List<Session> Sessions)>
        SeedPaidEnrollmentAsync()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        studentWallet.CreditAvailable(1_000_000m, DateTime.UtcNow);
        Db.Wallets.Add(studentWallet);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(bookingDto.Id));

        var booking = await Db.Bookings.SingleAsync(b => b.Id == bookingDto.Id);
        var sessions = await Db.Sessions
            .Where(s => s.Enrollment.BookingId == booking.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        return (studentUser, tutorUser, tutor, admin, booking, sessions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingLock_PreventsGraceTransitionAndPayout(bool expired)
    {
        var (_, _, tutor, _, _, sessions) = await SeedPaidEnrollmentAsync();
        await using var transaction = await Db.Database.BeginTransactionAsync();
        var session = sessions[0];
        // Scan only past sessions, not other tests' current bookings.
        var now = DateTime.UtcNow.AddYears(-1);
        session.Schedule(now.AddHours(-16), now.AddHours(-15));
        if (expired)
            session.TryStartGracePeriod(now.AddHours(-14), TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();
        var expectedStatus = session.Status;
        var before = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);
        Db.ChangeTracker.Clear();

        using var services = new ServiceCollection()
            .AddSingleton<IAppDbContext>(Db)
            .BuildServiceProvider();
        var job = new SessionPayoutService(services.GetRequiredService<IServiceScopeFactory>(),
            new MutableClock(now), NullLogger<SessionPayoutService>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            job.ProcessDueSessionsAsync(CancellationToken.None));
        Assert.Contains(nameof(ITransactionLock), error.Message);

        var saved = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        saved.Status.Should().Be(expectedStatus);
        saved.IsPayoutReleased.Should().BeFalse();
        var after = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == before.Id);
        after.AvailableBalance.Should().Be(before.AvailableBalance);
        after.PendingBalance.Should().Be(before.PendingBalance);
        (await Db.WalletTransactions.AnyAsync(t => t.ReferenceId == session.Id)).Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task EndedScheduledSession_OpensGracePeriodOnce_WithDurableOutbox()
    {
        var (_, _, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-2), now.AddHours(-1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new AutoPayoutJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutoPayoutJob>.Instance);

        (await job.ProcessAutoPayoutAsync(CancellationToken.None)).Should().BeGreaterThan(0);
        var awaiting = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        awaiting.Status.Should().Be(SessionStatus.AwaitingPayout);
        awaiting.GracePeriodEndsAt.Should().BeAfter(awaiting.GracePeriodStartedAt!.Value);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.AggregateId == session.Id &&
            m.EventType == BusinessEventTypes.GracePeriodStarted)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.AggregateId == session.Id &&
            m.EventType == BusinessEventTypes.GracePeriodClosingSoon)).Should().Be(1);

        await job.ProcessAutoPayoutAsync(CancellationToken.None);
        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status
            .Should().Be(SessionStatus.AwaitingPayout);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.AggregateId == session.Id &&
            m.EventType == BusinessEventTypes.GracePeriodStarted)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.AggregateId == session.Id &&
            m.EventType == BusinessEventTypes.GracePeriodClosingSoon)).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ExpiredGracePeriod_ReleasesNetPayoutAndAppendsLedgerEntry_Idempotently()
    {
        var (_, _, tutor, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-16), now.AddHours(-15));
        session.TryStartGracePeriod(now.AddHours(-14), TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new AutoPayoutJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutoPayoutJob>.Instance);

        // Two competing ticks use separate scopes. Only one may release this session.
        var counts = await Task.WhenAll(
            job.ProcessAutoPayoutAsync(CancellationToken.None),
            job.ProcessAutoPayoutAsync(CancellationToken.None));
        counts.Sum().Should().BeGreaterThan(0);
        // A later tick must still be a no-op for the released session.
        await job.ProcessAutoPayoutAsync(CancellationToken.None);

        var completed = await Db.Sessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
        completed.Status.Should().Be(SessionStatus.Completed);
        completed.IsPayoutReleased.Should().BeTrue();

        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == tutor.Id);
        wallet.PendingBalance.Should().Be(600_000m);
        wallet.AvailableBalance.Should().Be(1_270_000m);

        var payout = await Db.Transactions.AsNoTracking().SingleAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        payout.Amount.Should().Be(300_000m);
        payout.PlatformFeeAmount.Should().Be(30_000m);
        payout.PayoutAmount.Should().Be(270_000m);

        var ledger = await Db.WalletTransactions.AsNoTracking().SingleAsync(t =>
            t.ReferenceId == session.Id && t.Type == WalletTransactionType.SessionPayoutCredit);
        ledger.Amount.Should().Be(270_000m);
        ledger.BalanceBefore.Should().Be(1_000_000m);
        ledger.BalanceAfter.Should().Be(1_270_000m);
    }

    [Fact]
    public async Task FailedSessionDoesNotPolluteNextSessionCommit_AndRollsBackCleanly()
    {
        var (_, _, tutor, _, booking, sessions) = await SeedPaidEnrollmentAsync();
        var now = DateTime.UtcNow;
        foreach (var session in sessions.Take(2))
        {
            session.Schedule(now.AddHours(-16), now.AddHours(-15));
            session.TryStartGracePeriod(now.AddHours(-14), TimeSpan.FromHours(12));
        }

        // The first payout will fail its unique gateway-reference constraint
        // after in-memory session and wallet mutations have already happened.
        Db.Transactions.Add(new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending,
            Amount = sessions[0].SessionPrice,
            PaymentGatewayRef = $"AutoPayout-{sessions[0].Id:N}",
            CreatedAt = now
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new AutoPayoutJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutoPayoutJob>.Instance);
        (await job.ProcessAutoPayoutAsync(CancellationToken.None)).Should().BeGreaterThan(0);

        var fresh = await Db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessions[0].Id || s.Id == sessions[1].Id)
            .ToListAsync();
        fresh.Single(s => s.Id == sessions[0].Id).Status.Should().Be(SessionStatus.AwaitingPayout);
        fresh.Single(s => s.Id == sessions[0].Id).IsPayoutReleased.Should().BeFalse();
        fresh.Single(s => s.Id == sessions[1].Id).Status.Should().Be(SessionStatus.Completed);
        fresh.Single(s => s.Id == sessions[1].Id).IsPayoutReleased.Should().BeTrue();

        // Rollback integrity: only session[1] was paid out (300k debited from 900k Pending -> 600k, +270k Available)
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);
        wallet.PendingBalance.Should().Be(600_000m);
        wallet.AvailableBalance.Should().Be(1_270_000m);

        (await Db.Transactions.AsNoTracking().CountAsync(t => t.SessionId == sessions[0].Id &&
            t.Type == TransactionType.SessionPayoutCredit)).Should().Be(0);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.ReferenceId == sessions[0].Id)).Should().Be(0);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.AggregateId == sessions[0].Id &&
            m.EventType == BusinessEventTypes.SessionCompleted)).Should().Be(0);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.SessionId == sessions[1].Id &&
            t.Type == TransactionType.SessionPayoutCredit)).Should().Be(1);
    }

    [Fact]
    public async Task Exact12HourBoundary_ReportRequiresStrictlyBeforeDeadline_PayoutRunsAtOrAfterDeadline()
    {
        var (studentUser, _, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var graceStart = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var deadline = graceStart.AddHours(12);

        // Session 1: test exact boundary now == deadline (Report & CreateDispute rejected, Payout succeeds)
        sessions[0].Schedule(graceStart.AddHours(-2), graceStart.AddHours(-1));
        sessions[0].TryStartGracePeriod(graceStart, TimeSpan.FromHours(12)).Should().BeTrue();

        // Session 2: test strictly before boundary now == deadline - 1s (Payout skipped, Report succeeds)
        sessions[1].Schedule(graceStart.AddHours(-2), graceStart.AddHours(-1));
        sessions[1].TryStartGracePeriod(graceStart, TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        // 1. At now == deadline - 1 second: Payout must NOT release; Report MUST succeed.
        var beforeDeadlineClock = new MutableClock(deadline.AddSeconds(-1));
        var payoutBefore = new SessionPayoutService(scopeFactory, beforeDeadlineClock, NullLogger<SessionPayoutService>.Instance);
        await payoutBefore.ProcessDueSessionsAsync(CancellationToken.None);

        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[1].Id)).Status
            .Should().Be(SessionStatus.AwaitingPayout);

        using (var disputeScope = scopeFactory.CreateScope())
        {
            var actor = new TestCurrentUserService();
            actor.Set(studentUser.Id, UserRole.Student);
            var disputeHandler = new CreateDisputeCommandHandler(
                disputeScope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                beforeDeadlineClock,
                actor,
                disputeScope.ServiceProvider.GetRequiredService<ITransactionLock>());
            var created = await disputeHandler.Handle(
                new CreateDisputeCommand(sessions[1].Id, DisputeReason.Other, "Reported 1 second before 12h deadline"),
                CancellationToken.None);
            created.Status.Should().Be(DisputeStatus.Open);
            (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[1].Id)).HasIssueReport.Should().BeTrue();
        }

        // 2. At exact now == deadline: CreateDispute MUST reject; Payout MUST release!
        var atDeadlineClock = new MutableClock(deadline);
        using (var disputeScope = scopeFactory.CreateScope())
        {
            var actor = new TestCurrentUserService();
            actor.Set(studentUser.Id, UserRole.Student);
            var disputeHandler = new CreateDisputeCommandHandler(
                disputeScope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                atDeadlineClock,
                actor,
                disputeScope.ServiceProvider.GetRequiredService<ITransactionLock>());

            var actDispute = () => disputeHandler.Handle(
                new CreateDisputeCommand(sessions[0].Id, DisputeReason.Other, "Too late dispute at exact deadline"),
                CancellationToken.None);
            await actDispute.Should().ThrowAsync<BadRequestException>();
        }

        var payoutAtDeadline = new SessionPayoutService(scopeFactory, atDeadlineClock, NullLogger<SessionPayoutService>.Instance);
        (await payoutAtDeadline.ProcessDueSessionsAsync(CancellationToken.None)).Should().BeGreaterThan(0);

        var session0After = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[0].Id);
        session0After.Status.Should().Be(SessionStatus.Completed);
        session0After.IsPayoutReleased.Should().BeTrue();

        // Session 2 (reported before deadline) must remain frozen in AwaitingPayout even after deadline
        var session1After = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[1].Id);
        session1After.Status.Should().Be(SessionStatus.AwaitingPayout);
        session1After.IsPayoutReleased.Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Concurrent_CreateDispute_And_AutoPayout_AreMutuallyExclusive()
    {
        var (studentUser, _, tutor, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var graceStart = DateTime.UtcNow.AddHours(-12);
        session.Schedule(graceStart.AddHours(-2), graceStart.AddHours(-1));
        session.TryStartGracePeriod(graceStart, TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var deadline = session.GracePeriodEndsAt!.Value;

        // Race two independent Postgres transactions locking the same Session row:
        // CreateDispute tries right before deadline while Payout tries at deadline.
        var reportSucceeded = false;
        var reportTask = Task.Run(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(studentUser.Id, UserRole.Student);
            var handler = new CreateDisputeCommandHandler(
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                new MutableClock(deadline.AddMilliseconds(-50)),
                actor,
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(
                    new CreateDisputeCommand(session.Id, DisputeReason.Other, "Concurrent dispute filing before deadline."),
                    CancellationToken.None);
                reportSucceeded = true;
            }
            catch (Exception ex) when (ex is BadRequestException or ConflictException or InvalidOperationException)
            {
                reportSucceeded = false;
            }
        });

        var payoutTask = Task.Run(async () =>
        {
            var payoutService = new SessionPayoutService(
                scopeFactory,
                new MutableClock(deadline.AddSeconds(1)),
                NullLogger<SessionPayoutService>.Instance);
            await payoutService.ProcessDueSessionsAsync(CancellationToken.None);
        });

        await Task.WhenAll(reportTask, payoutTask);

        var finalSession = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        var payoutCount = await Db.Transactions.AsNoTracking()
            .CountAsync(t => t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        var disputeCount = await Db.Disputes.AsNoTracking().CountAsync(d => d.SessionId == session.Id);
        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);

        if (reportSucceeded)
        {
            // Report acquired lock first -> payout must NOT have released
            finalSession.Status.Should().Be(SessionStatus.AwaitingPayout);
            finalSession.HasIssueReport.Should().BeTrue();
            finalSession.IsPayoutReleased.Should().BeFalse();
            disputeCount.Should().Be(1);
            payoutCount.Should().Be(0);
            tutorWallet.PendingBalance.Should().Be(900_000m);
        }
        else
        {
            // Payout acquired lock first -> report must NOT have created a dispute
            finalSession.Status.Should().Be(SessionStatus.Completed);
            finalSession.IsPayoutReleased.Should().BeTrue();
            finalSession.HasIssueReport.Should().BeFalse();
            disputeCount.Should().Be(0);
            payoutCount.Should().Be(1);
            tutorWallet.PendingBalance.Should().Be(600_000m);
        }
    }

    [Fact]
    public async Task EscrowShortfall_QuarantinesWithPayoutBlockedReasonAndAuditLog_WithoutSettingHasIssueReport_ThenAdminUnblockAllowsPayout()
    {
        var (_, _, tutor, admin, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-16), now.AddHours(-15));
        session.TryStartGracePeriod(now.AddHours(-14), TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();

        // Corrupt PendingBalance below SessionPrice (300,000) to simulate an accounting invariant violation
        await Db.Wallets
            .Where(w => w.TutorProfileId == tutor.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.PendingBalance, 50_000m));
        Db.ChangeTracker.Clear();

        var job = new AutoPayoutJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutoPayoutJob>.Instance);

        // Tick 1: should quarantine with PayoutBlockedReason + SESSION_PAYOUT_BLOCKED AuditLog (NOT HasIssueReport!)
        await job.ProcessAutoPayoutAsync(CancellationToken.None);

        var blocked = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        blocked.Status.Should().Be(SessionStatus.AwaitingPayout);
        blocked.HasIssueReport.Should().BeFalse();
        blocked.IsPayoutReleased.Should().BeFalse();
        blocked.PayoutBlockedReason.Should().NotBeNullOrWhiteSpace();
        blocked.PayoutBlockedReason.Should().Contain("pending balance");

        var blockAudits = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityId == session.Id.ToString() && a.Action == "SESSION_PAYOUT_BLOCKED")
            .ToListAsync();
        blockAudits.Should().ContainSingle();

        // Balances and transactions must be untouched
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(50_000m);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit)).Should().Be(0);

        // Tick 2: blocked session must be skipped (no duplicate audit log!)
        await job.ProcessAutoPayoutAsync(CancellationToken.None);
        (await Db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntityId == session.Id.ToString() && a.Action == "SESSION_PAYOUT_BLOCKED"))
            .Should().Be(1);

        // Admin reconciles escrow and unblocks via HTTP endpoint
        await Db.Wallets
            .Where(w => w.TutorProfileId == tutor.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.PendingBalance, 900_000m));

        SetCurrentUser(admin.Id, UserRole.Admin);
        using var adminClient = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));

        var unblockUrl = $"/api/v1/admin/sessions/{session.Id}/unblock-payout";
        var unblockResp = await adminClient.PostAsJsonAsync(unblockUrl, new { reason = "Escrow balance reconciled by finance admin" });
        unblockResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Second unblock must return 409 Conflict (already unblocked)
        var secondUnblockResp = await adminClient.PostAsJsonAsync(unblockUrl, new { reason = "Duplicate unblock attempt" });
        secondUnblockResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).PayoutBlockedReason.Should().BeNull();
        (await Db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntityId == session.Id.ToString() && a.Action == "SESSION_PAYOUT_UNBLOCKED"))
            .Should().Be(1);

        // Tick 3: payout now releases cleanly
        (await job.ProcessAutoPayoutAsync(CancellationToken.None)).Should().BeGreaterThan(0);

        var released = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        released.Status.Should().Be(SessionStatus.Completed);
        released.IsPayoutReleased.Should().BeTrue();
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).AvailableBalance.Should().Be(1_270_000m);
    }

    [Fact]
    public async Task CreateDispute_CancelsPendingClosingSoonOutbox_AndLiveGuardBlocksAlreadyClaimedEvent()
    {
        var (studentUser, tutorUser, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-2), now.AddHours(-1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new AutoPayoutJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AutoPayoutJob>.Instance);
        (await job.ProcessAutoPayoutAsync(CancellationToken.None)).Should().BeGreaterThan(0);

        var pendingClosingSoon = await Db.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.AggregateId == session.Id && m.EventType == BusinessEventTypes.GracePeriodClosingSoon);
        pendingClosingSoon.Status.Should().Be(OutboxMessageStatus.Pending);

        var closingEvent = JsonSerializer.Deserialize<GracePeriodClosingSoonEvent>(
            pendingClosingSoon.Payload,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        SetCurrentUser(studentUser.Id, UserRole.Student);
        await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.Other, "Tutor disconnected mid-session and never returned."));

        var afterReportOutbox = await Db.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.Id == pendingClosingSoon.Id);
        afterReportOutbox.Status.Should().Be(OutboxMessageStatus.Cancelled);

        // Even if a worker had already claimed the message into Processing before the report committed,
        // dispatching GracePeriodClosingSoonEvent must emit 0 notifications and 0 emails.
        using var dispatchScope = Factory.Services.CreateScope();
        var publisher = dispatchScope.ServiceProvider.GetRequiredService<IPublisher>();
        await publisher.Publish(closingEvent, CancellationToken.None);

        (await Db.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == studentUser.Id && n.Type == BusinessEventTypes.GracePeriodClosingSoon))
            .Should().Be(0);
        (await Db.EmailDeliveries.AsNoTracking()
            .CountAsync(e => e.ToEmail == studentUser.Email && e.Subject.Contains("báo cáo sự cố")))
            .Should().Be(0);
    }
}
