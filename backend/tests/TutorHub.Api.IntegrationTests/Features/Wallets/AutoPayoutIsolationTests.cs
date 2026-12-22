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
using TutorHub.Application.Common.Notifications;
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
    public async Task ConcurrentReminderJobs_NotifyEligibleParticipantsOnlyOnce(bool closing)
    {
        var (student, tutor, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session = sessions[0];
        var now = DateTime.UtcNow;
        if (closing)
        {
            session.Schedule(now.AddHours(-13), now.AddHours(-12), now.AddDays(-3));
            session.TryStartGracePeriod(now.AddHours(-11), TimeSpan.FromHours(12)).Should().BeTrue();
        }
        else
        {
            session.Schedule(now.AddHours(23), now.AddHours(24), now.AddDays(-1));
        }

        var reminder = closing
            ? Reminder.ForGraceDeadline(session.Id, session.GracePeriodEndsAt!.Value, now.AddHours(-11))
            : Reminder.ForClass(session.Id, session.StartAt!.Value, now.AddDays(-1))!;
        Db.Reminders.Add(reminder);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopes = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var tab = await SignalRRealtimeDeliveryTests.TestSignalRClient.ConnectAsync(
            Factory, "notifications", jwt.GenerateAccessToken(student), timeout.Token);
        await using var tutorTab = closing ? null : await SignalRRealtimeDeliveryTests.TestSignalRClient.ConnectAsync(
            Factory, "notifications", jwt.GenerateAccessToken(tutor), timeout.Token);
        var jobs = Enumerable.Range(0, 3).Select(_ =>
            new SessionReminderJob(scopes, new MutableClock(now), NullLogger<SessionReminderJob>.Instance)).ToList();
        await Task.WhenAll(jobs.Select(job => job.ProcessDueAsync(CancellationToken.None)));
        await jobs[0].ProcessDueAsync(CancellationToken.None);

        var type = closing ? NotificationTypes.GracePeriodClosingSoon : NotificationTypes.SessionReminderDue;
        var reminders = await Db.Notifications.Where(n => n.Type == type &&
            n.DeepLink != null && n.DeepLink.EndsWith(session.Id.ToString())).ToListAsync();
        var recipients = closing ? new[] { student.Id } : new[] { student.Id, tutor.Id };
        reminders.Select(n => n.UserId).Should().BeEquivalentTo(recipients);
        foreach (var item in reminders)
            Emails.Sent.Should().ContainSingle(m => m.CorrelationId == $"email:{item.Id}");
        using var push = await tab.ReadInvocationAsync("ReceiveNotification", timeout.Token);
        push.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid()
            .Should().Be(reminders.Single(n => n.UserId == student.Id).Id);
        if (tutorTab != null)
        {
            using var tutorPush = await tutorTab.ReadInvocationAsync("ReceiveNotification", timeout.Token);
            tutorPush.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid()
                .Should().Be(reminders.Single(n => n.UserId == tutor.Id).Id);
        }
        var saved = await Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == reminder.Id);
        saved.Status.Should().Be(ReminderStatus.Processed);
        saved.ProcessedAt.Should().BeCloseTo(now, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task ReminderScan_PagesPastStaleRowsAndSkipsExpiredAndFutureReminders()
    {
        var (student, tutor, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var now = DateTime.UtcNow;
        var start = now.AddHours(23);
        var created = now.AddDays(-1);
        // More than one page with the same due time, left over from cancelled schedules.
        var stale = Enumerable.Range(1, 101).Select(i =>
        {
            var session = new Session
            {
                Id = Guid.NewGuid(), EnrollmentId = sessions[0].EnrollmentId, SessionNumber = sessions.Count + i
            };
            session.Schedule(start, start.AddHours(1), created);
            session.Cancel("Cancelled before the scan", created.AddHours(1));
            Db.Sessions.Add(session);
            return Reminder.ForClass(session.Id, start, created)!;
        }).ToList();
        Db.Reminders.AddRange(stale);

        sessions[0].Schedule(now, now.AddHours(1), now.AddDays(-2));
        var expired = Reminder.ForClass(sessions[0].Id, now, now.AddDays(-2))!;
        sessions[1].Schedule(now.AddDays(3), now.AddDays(3).AddHours(1), now);
        var future = Reminder.ForClass(sessions[1].Id, sessions[1].StartAt!.Value, now)!;
        sessions[2].Schedule(now.AddDays(4), now.AddDays(4).AddHours(1), now);
        var moved = Reminder.ForClass(sessions[2].Id, start, created)!;
        Db.Reminders.AddRange(expired, future, moved);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new SessionReminderJob(Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new MutableClock(now), NullLogger<SessionReminderJob>.Instance);
        await job.ProcessDueAsync(CancellationToken.None);

        var staleIds = stale.Select(r => r.Id).ToArray();
        (await Db.Reminders.CountAsync(r => staleIds.Contains(r.Id) && r.Status == ReminderStatus.Cancelled))
            .Should().Be(staleIds.Length);
        (await Db.Reminders.SingleAsync(r => r.Id == expired.Id)).Status.Should().Be(ReminderStatus.Expired);
        (await Db.Reminders.SingleAsync(r => r.Id == future.Id)).Status.Should().Be(ReminderStatus.Pending);
        (await Db.Reminders.SingleAsync(r => r.Id == moved.Id)).Status.Should().Be(ReminderStatus.Cancelled);
        (await Db.Notifications.AnyAsync(n => n.Type == NotificationTypes.SessionReminderDue &&
            (n.UserId == student.Id || n.UserId == tutor.Id))).Should().BeFalse();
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
    public async Task EndedScheduledSession_OpensGracePeriodOnce_WithDurableNotifications()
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
        (await Db.Notifications.CountAsync(n => n.Type == NotificationTypes.GracePeriodStarted &&
            n.DeepLink != null && n.DeepLink.EndsWith(session.Id.ToString()))).Should().Be(2);
        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.SessionId == session.Id && r.Status == ReminderStatus.Pending))
            .DueAt.Should().Be(awaiting.GracePeriodEndsAt!.Value.AddHours(-2));

        await job.ProcessAutoPayoutAsync(CancellationToken.None);
        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status
            .Should().Be(SessionStatus.AwaitingPayout);
        (await Db.Notifications.CountAsync(n => n.Type == NotificationTypes.GracePeriodStarted &&
            n.DeepLink != null && n.DeepLink.EndsWith(session.Id.ToString()))).Should().Be(2);
        awaiting = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.SessionId == session.Id && r.Status == ReminderStatus.Pending))
            .DueAt.Should().Be(awaiting.GracePeriodEndsAt!.Value.AddHours(-2));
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
        Db.Reminders.Add(Reminder.ForGraceDeadline(session.Id, session.GracePeriodEndsAt!.Value, now.AddHours(-14)));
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
        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.SessionId == session.Id))
            .Status.Should().Be(ReminderStatus.Cancelled);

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
        (await Db.Notifications.CountAsync(n => n.Type == NotificationTypes.SessionCompleted &&
            n.DeepLink != null && n.DeepLink.EndsWith(sessions[0].Id.ToString()))).Should().Be(0);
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
                new RecordingEmailSender().CreateService(disputeScope.ServiceProvider.GetRequiredService<IAppDbContext>()),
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
                new RecordingEmailSender().CreateService(disputeScope.ServiceProvider.GetRequiredService<IAppDbContext>()),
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
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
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
    public async Task CreateDispute_ClearsClosingReminder()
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

        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.SessionId == session.Id)).Status.Should().Be(ReminderStatus.Pending);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.Other, "Tutor disconnected mid-session and never returned."));

        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.SessionId == session.Id)).Status.Should().Be(ReminderStatus.Cancelled);
        (await Db.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == studentUser.Id && n.Type == NotificationTypes.GracePeriodClosingSoon))
            .Should().Be(0);
        Emails.Sent.Should().NotContain(e => e.ToEmail == studentUser.Email && e.Subject.Contains("báo cáo sự cố"));
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentReminderJobs_BarrieredOnSessionLock_NotifyParticipantsOnce_AndRescheduleOrCancelSuppressesStaleNotice()
    {
        // Case 1: Two workers blocked on the same Session FOR UPDATE lock process the due reminder only once.
        var (student, tutor, _, _, _, sessions) = await SeedPaidEnrollmentAsync();
        var session1 = sessions[0];
        var now = DateTime.UtcNow;
        session1.Schedule(now.AddHours(23), now.AddHours(24), now.AddDays(-1));
        var dueReminder = Reminder.ForClass(session1.Id, session1.StartAt!.Value, now.AddDays(-1))!;
        Db.Reminders.Add(dueReminder);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopes = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var worker1 = new SessionReminderJob(scopes, new MutableClock(now), NullLogger<SessionReminderJob>.Instance);
        var worker2 = new SessionReminderJob(scopes, new MutableClock(now), NullLogger<SessionReminderJob>.Instance);

        await using (var barrier = await Db.Database.BeginTransactionAsync())
        {
            await Db.Sessions
                .FromSqlInterpolated($"SELECT * FROM \"Sessions\" WHERE \"Id\" = {session1.Id} FOR UPDATE")
                .AsNoTracking()
                .FirstAsync();
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            var run1 = worker1.ProcessDueAsync(CancellationToken.None);
            var run2 = worker2.ProcessDueAsync(CancellationToken.None);

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), run1, run2);
            }
            finally
            {
                await barrier.CommitAsync();
            }

            await Task.WhenAll(run1, run2).WaitAsync(TimeSpan.FromSeconds(15));
        }

        var notices = await Db.Notifications.AsNoTracking()
            .Where(n => n.Type == NotificationTypes.SessionReminderDue
                && n.DeepLink != null && n.DeepLink.EndsWith(session1.Id.ToString()))
            .ToListAsync();
        notices.Select(n => n.UserId).Should().BeEquivalentTo([student.Id, tutor.Id]);
        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == dueReminder.Id))
            .Status.Should().Be(ReminderStatus.Processed);

        // Case 2: Reschedule committed before reminder worker acquires session lock -> zero notices for old schedule.
        var session2 = await Db.Sessions.SingleAsync(s => s.Id == sessions[1].Id);
        var oldStart = now.AddHours(23);
        session2.Schedule(oldStart, oldStart.AddHours(1), now.AddDays(-1));
        var staleRescheduleReminder = Reminder.ForClass(session2.Id, oldStart, now.AddDays(-1))!;
        Db.Reminders.Add(staleRescheduleReminder);

        // Case 3: Cancel committed before reminder worker acquires session lock -> zero notices for cancelled schedule.
        var session3 = await Db.Sessions.SingleAsync(s => s.Id == sessions[2].Id);
        var cancelStart = now.AddHours(23);
        session3.Schedule(cancelStart, cancelStart.AddHours(1), now.AddDays(-1));
        var staleCancelReminder = Reminder.ForClass(session3.Id, cancelStart, now.AddDays(-1))!;
        Db.Reminders.Add(staleCancelReminder);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // Reschedule session2 and cancel session3 through real handlers before workers run past the Session barrier.
        SetCurrentUser(tutor.Id, UserRole.Tutor);
        await SendAsync(new TutorHub.Application.Features.Sessions.ScheduleSession.ScheduleSessionCommand(
            session2.Id, now.AddDays(4), now.AddDays(4).AddHours(1)));
        await SendAsync(new TutorHub.Application.Features.Sessions.CancelSession.CancelSessionCommand(
            session3.Id, "Tutor unavailable"));

        // Re-activate stale Pending reminder rows directly to prove SessionReminderJob rejects stale schedules
        // even if it scanned the old reminder IDs before reschedule/cancel committed.
        // Drop the new future Pending reminder on session2 first so partial unique index allows only the stale test row.
        await Db.Reminders
            .Where(r => r.SessionId == session2.Id && r.Id != staleRescheduleReminder.Id && r.Status == ReminderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReminderStatus.Cancelled));
        await Db.Reminders
            .Where(r => r.Id == staleRescheduleReminder.Id || r.Id == staleCancelReminder.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReminderStatus.Pending));

        var workerAfterMutation = new SessionReminderJob(scopes, new MutableClock(now), NullLogger<SessionReminderJob>.Instance);
        await workerAfterMutation.ProcessDueAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == staleRescheduleReminder.Id))
            .Status.Should().Be(ReminderStatus.Cancelled);
        (await Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == staleCancelReminder.Id))
            .Status.Should().Be(ReminderStatus.Cancelled);
        (await Db.Notifications.AsNoTracking().AnyAsync(n =>
            n.Type == NotificationTypes.SessionReminderDue
            && n.DeepLink != null
            && (n.DeepLink.EndsWith(session2.Id.ToString()) || n.DeepLink.EndsWith(session3.Id.ToString()))))
            .Should().BeFalse();
    }
}
