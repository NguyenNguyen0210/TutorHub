using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class BookingTimeoutAndLockIntegrationTests : IntegrationTestBase
{
    public BookingTimeoutAndLockIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task PostgresTransactionLock_WithoutActiveTransaction_ThrowsInvalidOperationException()
    {
        var txLock = Factory.Services.GetRequiredService<ITransactionLock>();

        var actRow = () => txLock.LockRowAsync(Db, $"SELECT 1", CancellationToken.None);
        var actRowIds = () => txLock.LockRowIdsAsync(Db, $"SELECT \"Id\" AS \"Value\" FROM \"Users\" WHERE FALSE", CancellationToken.None);

        await actRow.Should().ThrowAsync<InvalidOperationException>();
        await actRowIds.Should().ThrowAsync<InvalidOperationException>();

        await using var tx = await txLock.BeginTransactionAsync(Db, CancellationToken.None);
        await txLock.LockRowAsync(Db, $"SELECT 1", CancellationToken.None);
        var locked = await txLock.LockRowIdsAsync(Db, $"SELECT \"Id\" AS \"Value\" FROM \"Users\" WHERE FALSE", CancellationToken.None);
        locked.Should().BeEmpty();
        await tx!.CommitAsync();
    }

    [Fact]
    public async Task ProcessBookingTimeouts_ConcurrentWithPayment_DoesNotOverwritePaidBooking()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var now = StubIntegrationClock.Instance.UtcNow;

        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            HoldingExpiresAt = now.AddMinutes(-2),
            CreatedAt = now.AddMinutes(-20)
        };
        Db.Bookings.Add(booking);
        await Db.SaveChangesAsync();

        // Simulate payment committing while timeout job runs concurrently on separate scopes
        using var scopePay = Factory.Services.CreateScope();
        using var scopeTimeout = Factory.Services.CreateScope();
        var payDb = scopePay.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>();
        var timeoutDb = scopeTimeout.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>();

        await using var payTx = await payDb.Database.BeginTransactionAsync();
        await payDb.Bookings
            .Where(b => b.Id == booking.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BookingStatus.Paid));

        var timeoutHandler = new ProcessBookingTimeoutsCommandHandler(
            timeoutDb,
            NullLogger<ProcessBookingTimeoutsCommandHandler>.Instance,
            StubIntegrationClock.Instance);

        var timeoutTask = timeoutHandler.Handle(new ProcessBookingTimeoutsCommand(), CancellationToken.None);
        await Task.Delay(50);
        await payTx.CommitAsync();

        await timeoutTask;

        var persisted = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id);
        persisted.Status.Should().Be(BookingStatus.Paid);
    }

    [Fact]
    public async Task ProcessBookingTimeouts_TwoConcurrentWorkers_ExpireBookingAtMostOnce()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var now = StubIntegrationClock.Instance.UtcNow;

        var expiredBooking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            HoldingExpiresAt = now.AddMinutes(-5),
            CreatedAt = now.AddMinutes(-20)
        };
        var activeExtendedBooking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            HoldingExpiresAt = now.AddMinutes(10),
            CreatedAt = now.AddMinutes(-5)
        };
        Db.Bookings.AddRange(expiredBooking, activeExtendedBooking);
        await Db.SaveChangesAsync();

        using var scope1 = Factory.Services.CreateScope();
        using var scope2 = Factory.Services.CreateScope();
        var handler1 = new ProcessBookingTimeoutsCommandHandler(
            scope1.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>(),
            NullLogger<ProcessBookingTimeoutsCommandHandler>.Instance,
            StubIntegrationClock.Instance);
        var handler2 = new ProcessBookingTimeoutsCommandHandler(
            scope2.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>(),
            NullLogger<ProcessBookingTimeoutsCommandHandler>.Instance,
            StubIntegrationClock.Instance);

        var counts = await Task.WhenAll(
            handler1.Handle(new ProcessBookingTimeoutsCommand(), CancellationToken.None),
            handler2.Handle(new ProcessBookingTimeoutsCommand(), CancellationToken.None));

        counts.Sum().Should().Be(1);

        var persistedExpired = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == expiredBooking.Id);
        persistedExpired.Status.Should().Be(BookingStatus.Expired);

        var persistedActive = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == activeExtendedBooking.Id);
        persistedActive.Status.Should().Be(BookingStatus.Holding);
    }
}
