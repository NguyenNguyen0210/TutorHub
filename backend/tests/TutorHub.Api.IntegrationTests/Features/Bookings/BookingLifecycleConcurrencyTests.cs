using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Bookings.GetBookingById;
using TutorHub.Application.Features.Bookings.GetMyBookings;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// PostgreSQL concurrency & lifecycle invariants for Module 5 — Lesson 5.1:
/// CreateBooking (StudentProfiles row lock + HTTP idempotency + lazy profile + post-lock clock),
/// CancelBooking (FOR UPDATE serialization + CancelledBy.Admin),
/// ProcessBookingTimeouts (ExecuteUpdateAsync conditional expiry),
/// and late/concurrent VNPay Return + IPN callbacks.
/// </summary>
public class BookingLifecycleConcurrencyTests : IntegrationTestBase
{
    public BookingLifecycleConcurrencyTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(User StudentUser, StudentProfile Student, Wallet StudentWallet, TutorProfile Tutor, User Admin, Service Service)>
        SeedCheckoutScenarioAsync(decimal walletBalance = 2_000_000m)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        if (walletBalance > 0)
        {
            wallet.CreditAvailable(walletBalance, DateTime.UtcNow);
        }
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return (studentUser, student, wallet, tutor, admin, service);
    }

    private static Dictionary<string, string> BuildSuccessIpn(Transaction tx, string txnNo = "99887766") =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_TmnCode"] = "TESTTMN",
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = tx.PaymentGatewayRef!,
            ["vnp_ResponseCode"] = "00",
            ["vnp_TransactionStatus"] = "00",
            ["vnp_TransactionNo"] = txnNo,
            ["vnp_Amount"] = (tx.Amount * 100m).ToString(CultureInfo.InvariantCulture),
            ["vnp_SecureHash"] = "dummy"
        };

    private async Task<PaymentWebhookAck> DispatchWebhookInFreshScopeAsync(Dictionary<string, string> parameters)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var handler = new HandlePaymentWebhookCommandHandler(
            new RecordingEmailSender().CreateService(context),
            context,
            StubIntegrationClock.Instance,
            new AlwaysValidGateway(),
            scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
            scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
            NullLogger<HandlePaymentWebhookCommandHandler>.Instance);

        return await handler.Handle(new HandlePaymentWebhookCommand(parameters), CancellationToken.None);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_ConcurrentRequestsWithDifferentAndSameIdempotencyKeys_ProduceSingleActiveHolding()
    {
        var (studentUser, student, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);

        using var client = Factory.CreateClient();
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(studentUser);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        async Task<Guid> PostBookingAsync(string idempotencyKey)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/bookings")
            {
                Content = JsonContent.Create(new { serviceId = service.Id })
            };
            req.Headers.Add("Idempotency-Key", idempotencyKey);
            var res = await client.SendAsync(req);
            res.StatusCode.Should().Be(HttpStatusCode.Created);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        }

        // Two concurrent tabs with DIFFERENT Idempotency-Keys -> StudentProfiles row lock serializes and reuses Holding.
        var key1 = $"booking-{Guid.NewGuid():N}";
        var key2 = $"booking-{Guid.NewGuid():N}";
        var ids = await Task.WhenAll(PostBookingAsync(key1), PostBookingAsync(key2));
        ids[0].Should().Be(ids[1]);

        // Replaying with the SAME Idempotency-Key returns the same booking without duplicates.
        var replayedId = await PostBookingAsync(key1);
        replayedId.Should().Be(ids[0]);

        (await Db.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.ServiceId == service.Id))
            .Should().Be(1);
    }

    [Fact]
    public async Task CreateBooking_WhenHoldingExpiredBeforeTimeoutJobRuns_CreatesNewHoldingBooking()
    {
        var (studentUser, student, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);

        var first = await SendAsync(new CreateBookingCommand(service.Id));
        var reused = await SendAsync(new CreateBookingCommand(service.Id));
        reused.Id.Should().Be(first.Id);

        // Simulate hold expiry without running ProcessBookingTimeoutsCommand yet.
        var entity = await Db.Bookings.SingleAsync(b => b.Id == first.Id);
        entity.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var fresh = await SendAsync(new CreateBookingCommand(service.Id));
        fresh.Id.Should().NotBe(first.Id);
        fresh.Status.Should().Be(BookingStatus.Holding);
        (await Db.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.ServiceId == service.Id))
            .Should().Be(2);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_ConcurrentRequestsForLegacyStudentWithoutProfile_ConvergeOnSingleProfileAndBooking()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var legacyStudent = new User
        {
            Id = Guid.NewGuid(),
            Email = $"legacy-{Guid.NewGuid():N}@test.local",
            FullName = "Legacy Student",
            PasswordHash = "hash",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        Db.Users.Add(legacyStudent);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(legacyStudent.Id, UserRole.Student);

        var results = await Task.WhenAll(
            SendAsync(new CreateBookingCommand(service.Id)),
            SendAsync(new CreateBookingCommand(service.Id)));

        results[0].Id.Should().Be(results[1].Id);
        (await Db.StudentProfiles.AsNoTracking().CountAsync(sp => sp.UserId == legacyStudent.Id)).Should().Be(1);
        (await Db.Bookings.AsNoTracking().CountAsync(b => b.ServiceId == service.Id && b.StudentProfile.UserId == legacyStudent.Id))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentCancelBookingAndPayFromWallet_NeverProducesCancelledBookingWithActiveEnrollment()
    {
        var (studentUser, _, wallet, _, _, service) = await SeedCheckoutScenarioAsync(walletBalance: 2_000_000m);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));

        async Task<bool> TryCancelAsync()
        {
            try
            {
                await SendAsync(new CancelBookingCommand(booking.Id, "Changed mind"));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        async Task<bool> TryPayAsync()
        {
            try
            {
                await SendAsync(new PayBookingFromWalletCommand(booking.Id));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        // Hold a real PostgreSQL FOR UPDATE row lock on the booking so both tasks queue behind the lock
        // and race the instant the barrier commits.
        var connString = Db.Database.GetConnectionString()!;
        await using var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var barrier = await barrierCtx.Database.BeginTransactionAsync();
        await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {booking.Id} FOR UPDATE");

        var cancelTask = Task.Run(TryCancelAsync);
        var payTask = Task.Run(TryPayAsync);
        await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, payTask);
        await barrier.CommitAsync();

        var cancelled = await cancelTask.WaitAsync(TimeSpan.FromSeconds(15));
        var paid = await payTask.WaitAsync(TimeSpan.FromSeconds(15));

        // Strictly mutually exclusive outcomes.
        (cancelled ^ paid).Should().BeTrue("either cancel or wallet payment must win, never both");

        var freshBooking = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id);
        var enrollmentCount = await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id);
        var freshWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id);

        if (paid)
        {
            freshBooking.Status.Should().Be(BookingStatus.Paid);
            enrollmentCount.Should().Be(1);
            freshWallet.AvailableBalance.Should().Be(2_000_000m - service.Price);
        }
        else
        {
            freshBooking.Status.Should().Be(BookingStatus.Cancelled);
            freshBooking.CancelledBy.Should().Be(CancelledBy.Student);
            enrollmentCount.Should().Be(0);
            freshWallet.AvailableBalance.Should().Be(2_000_000m);
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentCancelBookingAndVnPayIpn_SerializesCleanlyWithoutLostUpdate()
    {
        var (studentUser, _, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = created.Id,
            Amount = created.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending,
            PaymentGatewayRef = $"VNP-{created.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(tx);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        async Task<bool> TryCancelAsync()
        {
            try
            {
                await SendAsync(new CancelBookingCommand(created.Id, "Cancel race"));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var connString = Db.Database.GetConnectionString()!;
        await using var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var barrier = await barrierCtx.Database.BeginTransactionAsync();
        await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {created.Id} FOR UPDATE");

        var cancelTask = Task.Run(TryCancelAsync);
        var ipnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(BuildSuccessIpn(tx)));
        await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, ipnTask);
        await barrier.CommitAsync();

        var cancelled = await cancelTask.WaitAsync(TimeSpan.FromSeconds(15));
        var ack = await ipnTask.WaitAsync(TimeSpan.FromSeconds(15));
        ack.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        var enrollmentCount = await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == created.Id);
        var refundCount = await Db.Transactions.AsNoTracking()
            .CountAsync(t => t.BookingId == created.Id && t.Type == TransactionType.StudentRefund && t.SettlementRequired);

        if (cancelled)
        {
            // Cancel won first -> late IPN recorded pending refund and did NOT activate Enrollment.
            freshBooking.Status.Should().Be(BookingStatus.Cancelled);
            enrollmentCount.Should().Be(0);
            refundCount.Should().Be(1);
        }
        else
        {
            // IPN won first -> Paid + 1 Enrollment + Cancel received 409 Conflict.
            freshBooking.Status.Should().Be(BookingStatus.Paid);
            enrollmentCount.Should().Be(1);
            refundCount.Should().Be(0);
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task AdminCancel_SetsCancelledByAdmin_AndLateSuccessfulIpnRequiresRefundWithoutReviving()
    {
        var (studentUser, _, _, _, admin, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = created.Id,
            Amount = created.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending,
            PaymentGatewayRef = $"ADMINCANCEL-{created.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(tx);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // Admin manually cancels the Holding booking.
        SetCurrentUser(admin.Id, UserRole.Admin);
        var cancelled = await SendAsync(new CancelBookingCommand(created.Id, "Admin policy cancellation"));
        cancelled.Status.Should().Be(BookingStatus.Cancelled);
        cancelled.CancelledBy.Should().Be(CancelledBy.Admin);

        // Late successful VNPay callback arrives after Admin cancellation -> MUST NOT reactivate!
        var ack = await DispatchWebhookInFreshScopeAsync(BuildSuccessIpn(tx));
        ack.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        freshBooking.Status.Should().Be(BookingStatus.Cancelled);
        freshBooking.CancelledBy.Should().Be(CancelledBy.Admin);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == created.Id)).Should().BeFalse();

        var refund = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == created.Id && t.Type == TransactionType.StudentRefund);
        refund.Status.Should().Be(TransactionStatus.Pending);
        refund.SettlementRequired.Should().BeTrue();
        refund.Amount.Should().Be(created.TotalPrice);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentVnPayReturnAndIpn_ActivateEnrollmentExactlyOnce()
    {
        var (studentUser, _, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = created.Id,
            Amount = created.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending,
            PaymentGatewayRef = $"RETIPN-{created.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(tx);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var parameters = BuildSuccessIpn(tx, txnNo: "555111222");

        var connString = Db.Database.GetConnectionString()!;
        await using var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var barrier = await barrierCtx.Database.BeginTransactionAsync();
        await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {created.Id} FOR UPDATE");

        var returnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(parameters));
        var ipnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(parameters));
        await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), returnTask, ipnTask);
        await barrier.CommitAsync();

        var acks = await Task.WhenAll(returnTask, ipnTask).WaitAsync(TimeSpan.FromSeconds(15));
        acks.Select(a => a.Code).Should().BeEquivalentTo(["00", "02"]);
        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == created.Id)).Should().Be(1);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == created.Id && t.Type == TransactionType.StudentRefund))
            .Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task LockWaitExpiry_ReadsClockAfterAcquiringLockInCreateBookingAndPayFromWallet()
    {
        var (studentUser, student, _, _, _, service) = await SeedCheckoutScenarioAsync(walletBalance: 2_000_000m);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings.SingleAsync(b => b.Id == created.Id);
        var expiry = new DateTime(2026, 12, 15, 10, 15, 0, DateTimeKind.Utc);
        booking.HoldingExpiresAt = expiry;
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // 1. PayBookingFromWallet starts 1 second BEFORE expiry, waits on Bookings FOR UPDATE lock,
        //    clock advances 2 seconds PAST expiry while waiting -> must reject as expired!
        var connString = Db.Database.GetConnectionString()!;
        var payClock = new MutableClock(expiry.AddSeconds(-1));
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {created.Id} FOR UPDATE");

            var payTask = Task.Run(async () =>
            {
                using var scope = Factory.Services.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var handler = new PayBookingFromWalletCommandHandler(
                    new RecordingEmailSender().CreateService(ctx),
                    ctx,
                    payClock,
                    Factory.CurrentUser,
                    scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
                    NullLogger<PayBookingFromWalletCommandHandler>.Instance,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());

                return await handler.Handle(new PayBookingFromWalletCommand(created.Id), CancellationToken.None);
            });

            await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 1, timeout: TimeSpan.FromSeconds(10), payTask);
            payClock.UtcNow = expiry.AddSeconds(2);
            await lockTx.CommitAsync();

            var act = async () => await payTask.WaitAsync(TimeSpan.FromSeconds(15));
            await act.Should().ThrowAsync<BadRequestException>();
        }

        // 2. CreateBooking starts 1 second BEFORE expiry, waits on StudentProfiles FOR UPDATE row lock,
        //    clock advances 2 seconds PAST expiry while waiting -> must NOT reuse expired hold!
        var createClock = new MutableClock(expiry.AddSeconds(-1));
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE");

            var createTask = Task.Run(async () =>
            {
                using var scope = Factory.Services.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
                var handler = new CreateBookingCommandHandler(ctx, createClock, Factory.CurrentUser, txLock);
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 1, timeout: TimeSpan.FromSeconds(10), createTask);
            createClock.UtcNow = expiry.AddSeconds(2);
            await lockTx.CommitAsync();

            var nextBooking = await createTask.WaitAsync(TimeSpan.FromSeconds(15));
            nextBooking.Id.Should().NotBe(created.Id);
            nextBooking.HoldingExpiresAt.Should().Be(expiry.AddSeconds(2).AddMinutes(15));
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_CreateBooking_SameServiceReusesHolding_AndDifferentServicesBothSucceed()
    {
        var (studentUser, student, _, tutor, _, service1) = await SeedCheckoutScenarioAsync();
        var service2 = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = service1.SubjectId,
            Title = "Second Service Package",
            Description = "Distinct service offering for concurrent hold test.",
            Price = 450_000m,
            TotalSessions = 3,
            SessionDurationMinutes = 60,
            CreatedAt = DateTime.UtcNow
        };
        service2.Publish();
        Db.Services.Add(service2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(studentUser);

        async Task<Guid> PostBookingInOwnClientAsync(Guid serviceId, string idempotencyKey)
        {
            using var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/bookings")
            {
                Content = JsonContent.Create(new { serviceId })
            };
            req.Headers.Add("Idempotency-Key", idempotencyKey);
            var res = await client.SendAsync(req);
            res.StatusCode.Should().Be(HttpStatusCode.Created);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        }

        // Part 1: Barriered two tabs with different Idempotency-Keys for the SAME service -> single Holding.
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE");

            var tab1 = Task.Run(() => PostBookingInOwnClientAsync(service1.Id, $"tab1-{Guid.NewGuid():N}"));
            var tab2 = Task.Run(() => PostBookingInOwnClientAsync(service1.Id, $"tab2-{Guid.NewGuid():N}"));

            await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), tab1, tab2);
            await barrierTx.CommitAsync();

            var ids = await Task.WhenAll(tab1, tab2).WaitAsync(TimeSpan.FromSeconds(15));
            ids[0].Should().Be(ids[1]);
        }

        // Part 2: Concurrent bookings for TWO DIFFERENT services by the same student serialize cleanly and both succeed.
        var service3 = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = service1.SubjectId,
            Title = "Third Service Package",
            Description = "Another distinct service offering.",
            Price = 550_000m,
            TotalSessions = 4,
            SessionDurationMinutes = 60,
            CreatedAt = DateTime.UtcNow
        };
        service3.Publish();
        Db.Services.Add(service3);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE");

            var req2 = Task.Run(() => PostBookingInOwnClientAsync(service2.Id, $"svc2-{Guid.NewGuid():N}"));
            var req3 = Task.Run(() => PostBookingInOwnClientAsync(service3.Id, $"svc3-{Guid.NewGuid():N}"));

            await PostgresLockWaitHelper.WaitForLockWaitersAsync(Db, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), req2, req3);
            await barrierTx.CommitAsync();

            var distinctIds = await Task.WhenAll(req2, req3).WaitAsync(TimeSpan.FromSeconds(15));
            distinctIds[0].Should().NotBe(distinctIds[1]);
        }

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyCtx.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.ServiceId == service1.Id))
            .Should().Be(1);
        (await verifyCtx.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.Status == BookingStatus.Holding))
            .Should().Be(3);
    }

    [Fact]
    public async Task SoftDeletedSubject_BookingQueriesAndCancelReturnSafeFallback_AndCancelMessageIsAccurate()
    {
        var (studentUser, _, _, _, admin, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));

        // Soft-delete the Subject directly in DB.
        var subject = await Db.Subjects.SingleAsync(s => s.Id == service.SubjectId);
        subject.SoftDelete(admin.Id, DateTime.UtcNow);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var detail = await SendAsync(new GetBookingByIdQuery(created.Id));
        detail.SubjectName.Should().Be(BookingMapper.UnavailableSubjectFallback);

        var list = await SendAsync(new GetMyBookingsQuery(null, null, null, 1, 10));
        list.Items.Should().ContainSingle(i => i.Id == created.Id && i.SubjectName == BookingMapper.UnavailableSubjectFallback);

        // Unauthorized user gets 403 on GetBookingById.
        SetCurrentUser(Guid.NewGuid(), UserRole.Student);
        var forbidden = () => SendAsync(new GetBookingByIdQuery(created.Id));
        await forbidden.Should().ThrowAsync<ForbiddenException>();

        // HTTP cancel returns clean message (no false refund claim) and fallback SubjectName.
        SetCurrentUser(studentUser.Id, UserRole.Student);
        using var client = Factory.CreateClient();
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(studentUser);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var cancelResponse = await client.PostAsJsonAsync($"/api/v1/bookings/{created.Id}/cancel", new { reason = "No longer needed" });
        cancelResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await cancelResponse.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("message").GetString().Should().Be("Booking cancelled successfully.");
        doc.RootElement.GetProperty("data").GetProperty("subjectName").GetString().Should().Be(BookingMapper.UnavailableSubjectFallback);
    }

    private sealed class MutableClock(DateTime initial) : IClock
    {
        public DateTime UtcNow { get; set; } = initial;
    }

    private sealed class AlwaysValidGateway : IPaymentGateway
    {
        public string CreateRedirect(PaymentRedirectRequest request) => "https://sandbox.test/pay";

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters)
        {
            parameters.TryGetValue("vnp_TxnRef", out var txnRef);
            parameters.TryGetValue("vnp_Amount", out var amountStr);
            parameters.TryGetValue("vnp_TransactionNo", out var transactionNo);
            parameters.TryGetValue("vnp_ResponseCode", out var responseCode);
            decimal.TryParse(amountStr, out var rawAmount);

            return new PaymentCallbackResult(
                IsVerified: true,
                Error: null,
                MerchantReference: txnRef,
                Amount: rawAmount / 100m,
                IsSuccessful: true,
                ProviderTransactionId: transactionNo,
                GatewayResponseCode: responseCode);
        }

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome) => outcome switch
        {
            PaymentWebhookOutcome.Success => new PaymentWebhookAck("00", "Confirm Success"),
            PaymentWebhookOutcome.Duplicate => new PaymentWebhookAck("02", "Order already confirmed"),
            PaymentWebhookOutcome.NotFound => new PaymentWebhookAck("01", "Order not found"),
            PaymentWebhookOutcome.InvalidAmount => new PaymentWebhookAck("04", "Invalid amount"),
            PaymentWebhookOutcome.InvalidSignature => new PaymentWebhookAck("97", "Invalid Checksum"),
            _ => new PaymentWebhookAck("99", "Invalid Request")
        };
    }
}
