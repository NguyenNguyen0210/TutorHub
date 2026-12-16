using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.BackgroundJobs;
using TutorHub.Infrastructure.Idempotency;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Verifies that all three periodic background jobs remain safe under overlapping
/// workers (each running on an independent IServiceScope / AppDbContext / Postgres
/// connection) without any Redis distributed cron lock.
/// </summary>
public class BackgroundJobsConcurrencyTests : IntegrationTestBase
{
    public BackgroundJobsConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentAutoPayoutWorkers_GracePeriodStart_ProducesSingleTransitionAndOutbox()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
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
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(booking.Id));

        var session = await Db.Sessions.FirstAsync(s => s.Enrollment.BookingId == booking.Id && s.SessionNumber == 1);
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-2), now.AddHours(-1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var workers = Enumerable.Range(0, 3)
            .Select(_ => new AutoPayoutJob(scopeFactory, NullLogger<AutoPayoutJob>.Instance))
            .ToArray();

        await Task.WhenAll(workers.Select(w => w.ProcessAutoPayoutAsync(CancellationToken.None)));

        var fresh = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        fresh.Status.Should().Be(SessionStatus.AwaitingPayout);

        (await Db.OutboxMessages.AsNoTracking().CountAsync(m =>
            m.AggregateId == session.Id && m.EventType == BusinessEventTypes.GracePeriodStarted)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m =>
            m.AggregateId == session.Id && m.EventType == BusinessEventTypes.GracePeriodClosingSoon)).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentAutoPayoutWorkers_ExpiredGracePeriod_NeverDoublePaysOrDuplicatesLedgerOrOutbox()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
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
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(booking.Id));

        var session = await Db.Sessions.FirstAsync(s => s.Enrollment.BookingId == booking.Id && s.SessionNumber == 1);
        var now = DateTime.UtcNow;
        session.Schedule(now.AddHours(-16), now.AddHours(-15));
        session.TryStartGracePeriod(now.AddHours(-14), TimeSpan.FromHours(12)).Should().BeTrue();
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var workers = Enumerable.Range(0, 3)
            .Select(_ => new AutoPayoutJob(scopeFactory, NullLogger<AutoPayoutJob>.Instance))
            .ToArray();

        await Task.WhenAll(workers.Select(w => w.ProcessAutoPayoutAsync(CancellationToken.None)));

        var completed = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        completed.Status.Should().Be(SessionStatus.Completed);
        completed.IsPayoutReleased.Should().BeTrue();

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);
        tutorWallet.PendingBalance.Should().Be(600_000m);
        tutorWallet.AvailableBalance.Should().Be(1_270_000m);

        var payoutTx = await Db.Transactions.AsNoTracking().SingleAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.ReferenceId == session.Id && t.Type == WalletTransactionType.SessionPayoutCredit)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m =>
            m.AggregateId == session.Id && m.EventType == BusinessEventTypes.SessionCompleted)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m =>
            m.AggregateId == payoutTx.Id && m.EventType == BusinessEventTypes.EarningCreated)).Should().Be(1);
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m =>
            m.EventType == BusinessEventTypes.EarningCreated && m.Payload.Contains(session.Id.ToString()))).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentBookingTimeoutWorkers_ExpireHoldingBookingOnce()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);

        var created = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.SingleAsync(b => b.Id == created.Id);
        booking.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-5);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var counts = await Task.WhenAll(
            SendAsync(new ProcessBookingTimeoutsCommand()),
            SendAsync(new ProcessBookingTimeoutsCommand()),
            SendAsync(new ProcessBookingTimeoutsCommand()));

        counts.Sum().Should().BeGreaterThanOrEqualTo(1);
        var fresh = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        fresh.Status.Should().Be(BookingStatus.Expired);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentBookingTimeoutAndWalletPayment_NeverExpiresPaidBooking()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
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
        var created = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.SingleAsync(b => b.Id == created.Id);
        booking.HoldingExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        async Task<bool> TryPayAsync()
        {
            try
            {
                await SendAsync(new PayBookingFromWalletCommand(created.Id));
                return true;
            }
            catch (Exception ex) when (ex is ConflictException or BadRequestException)
            {
                return false;
            }
        }

        var payTask = TryPayAsync();
        var timeoutTask = SendAsync(new ProcessBookingTimeoutsCommand());
        await Task.WhenAll(payTask, timeoutTask);
        var paid = await payTask;

        // Run a second timeout sweep after payment completes to confirm a Paid booking is never expired.
        await SendAsync(new ProcessBookingTimeoutsCommand());

        var finalBooking = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        var enrollmentCount = await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == created.Id);
        var finalWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);

        if (paid)
        {
            finalBooking.Status.Should().Be(BookingStatus.Paid);
            enrollmentCount.Should().Be(1);
            finalWallet.AvailableBalance.Should().Be(1_000_000m - service.Price);
        }
        else
        {
            finalBooking.Status.Should().Be(BookingStatus.Expired);
            enrollmentCount.Should().Be(0);
            finalWallet.AvailableBalance.Should().Be(1_000_000m);
        }
    }

    [Fact]
    public async Task ConcurrentIdempotencyCleanupWorkers_PurgeExpiredCompletedAndKeepUnresolvedRecords()
    {
        var now = DateTime.UtcNow;
        var prefix = $"cleanup-race-{Guid.NewGuid():N}";

        var expiredCompleted = Enumerable.Range(0, 5).Select(i =>
        {
            var r = new IdempotencyRecord
            {
                Id = Guid.NewGuid(),
                Key = $"{prefix}-exp-{i}",
                Endpoint = "/api/v1/bookings",
                RequestHash = $"hash-exp-{i}",
                CreatedAt = now.AddDays(-2),
                ExpiresAt = now.AddMinutes(-10)
            };
            r.MarkCompleted(200, "application/json", "{}");
            return r;
        }).ToList();

        var freshCompleted = new IdempotencyRecord
        {
            Id = Guid.NewGuid(),
            Key = $"{prefix}-fresh",
            Endpoint = "/api/v1/bookings",
            RequestHash = "hash-fresh",
            CreatedAt = now,
            ExpiresAt = now.AddHours(23)
        };
        freshCompleted.MarkCompleted(200, "application/json", "{}");

        var oldProcessing = new IdempotencyRecord
        {
            Id = Guid.NewGuid(),
            Key = $"{prefix}-proc",
            Endpoint = "/api/v1/bookings",
            RequestHash = "hash-proc",
            Status = IdempotencyRecordStatus.Processing,
            CreatedAt = now.AddDays(-2),
            ExpiresAt = now.AddDays(-1)
        };

        var oldFailed = new IdempotencyRecord
        {
            Id = Guid.NewGuid(),
            Key = $"{prefix}-fail",
            Endpoint = "/api/v1/bookings",
            RequestHash = "hash-fail",
            CreatedAt = now.AddDays(-2),
            ExpiresAt = now.AddDays(-1)
        };
        oldFailed.MarkFailed();

        Db.IdempotencyRecords.AddRange(expiredCompleted);
        Db.IdempotencyRecords.AddRange(freshCompleted, oldProcessing, oldFailed);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var workers = Enumerable.Range(0, 3)
            .Select(_ => new IdempotencyCleanupJob(scopeFactory, NullLogger<IdempotencyCleanupJob>.Instance))
            .ToArray();

        await Task.WhenAll(workers.Select(w => w.PurgeExpiredRecordsAsync(CancellationToken.None)));

        var remainingKeys = await Db.IdempotencyRecords.AsNoTracking()
            .Where(r => r.Key.StartsWith(prefix))
            .Select(r => r.Key)
            .ToListAsync();

        remainingKeys.Should().BeEquivalentTo(new[]
        {
            freshCompleted.Key,
            oldProcessing.Key,
            oldFailed.Key
        });
    }
}
