using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
using TutorHub.Application.Features.Payments.DTOs;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Services.PauseService;
using TutorHub.Application.Features.Services.ResumeService;
using TutorHub.Application.Features.Services.UpdateService;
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
        Task<bool> cancelTask;
        Task<bool> payTask;
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrier = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {booking.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            cancelTask = Task.Run(TryCancelAsync);
            payTask = Task.Run(TryPayAsync);
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, payTask);
            }
            finally
            {
                await barrier.CommitAsync();
            }
        }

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
        Task<bool> cancelTask;
        Task<PaymentWebhookAck> ipnTask;
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrier = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {created.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            cancelTask = Task.Run(TryCancelAsync);
            ipnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(BuildSuccessIpn(tx)));
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, ipnTask);
            }
            finally
            {
                await barrier.CommitAsync();
            }
        }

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
        Task<PaymentWebhookAck> returnTask;
        Task<PaymentWebhookAck> ipnTask;
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrier = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {created.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            returnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(parameters));
            ipnTask = Task.Run(() => DispatchWebhookInFreshScopeAsync(parameters));
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), returnTask, ipnTask);
            }
            finally
            {
                await barrier.CommitAsync();
            }
        }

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
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);
            var payPid = new BackendPidCaptureInterceptor();

            var payTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(payPid).Options);
                using var scope = Factory.Services.CreateScope();
                var handler = new PayBookingFromWalletCommandHandler(
                    new RecordingEmailSender().CreateService(ctx),
                    ctx,
                    payClock,
                    Factory.CurrentUser,
                    new EnrollmentActivationService(ctx, scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TutorHub.Application.Options.PlatformFeeOptions>>()),
                    NullLogger<PayBookingFromWalletCommandHandler>.Instance,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());

                return await handler.Handle(new PayBookingFromWalletCommand(created.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, blockerPid, () => [payPid.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), payTask);
                payClock.UtcNow = expiry.AddSeconds(2);
            }
            finally
            {
                await lockTx.CommitAsync();
            }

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
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);
            var createPid = new BackendPidCaptureInterceptor();

            var createTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(createPid).Options);
                using var scope = Factory.Services.CreateScope();
                var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
                var handler = new CreateBookingCommandHandler(ctx, createClock, Factory.CurrentUser, txLock);
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, blockerPid, () => [createPid.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), createTask);
                createClock.UtcNow = expiry.AddSeconds(2);
            }
            finally
            {
                await lockTx.CommitAsync();
            }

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
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var tab1 = Task.Run(() => PostBookingInOwnClientAsync(service1.Id, $"tab1-{Guid.NewGuid():N}"));
            var tab2 = Task.Run(() => PostBookingInOwnClientAsync(service1.Id, $"tab2-{Guid.NewGuid():N}"));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), tab1, tab2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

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
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var req2 = Task.Run(() => PostBookingInOwnClientAsync(service2.Id, $"svc2-{Guid.NewGuid():N}"));
            var req3 = Task.Run(() => PostBookingInOwnClientAsync(service3.Id, $"svc3-{Guid.NewGuid():N}"));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), req2, req3);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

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

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_WhenServicePausedWhileWaitingOnStudentLock_AndOldHoldRemoved_RejectsWithoutCreatingBooking()
    {
        var (studentUser, student, _, tutor, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var oldHolding = await SendAsync(new CreateBookingCommand(service.Id));

        var connString = Db.Database.GetConnectionString()!;
        var createPid = new BackendPidCaptureInterceptor();
        Task<BookingDto> createTask;

        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);

            var studentCurrentUser = new TestCurrentUserService();
            studentCurrentUser.Set(studentUser.Id, UserRole.Student);

            createTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(createPid).Options);
                using var scope = Factory.Services.CreateScope();
                var handler = new CreateBookingCommandHandler(
                    ctx,
                    scope.ServiceProvider.GetRequiredService<IClock>(),
                    studentCurrentUser,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    blockerPid,
                    () => [createPid.CurrentPid],
                    expectedWaiterCount: 1,
                    timeout: TimeSpan.FromSeconds(10),
                    createTask);

                // While A waits on StudentProfiles FOR UPDATE, B pauses the service and cancels the old holding booking.
                await SendAsAsync(tutor.UserId, UserRole.Tutor, new PauseServiceCommand(service.Id));
                await SendAsAsync(studentUser.Id, UserRole.Student, new CancelBookingCommand(oldHolding.Id, "Cancel before pause"));
            }
            finally
            {
                await lockTx.CommitAsync();
            }
        }

        var act = async () => await createTask.WaitAsync(TimeSpan.FromSeconds(15));
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain("Only published services can be booked.");

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var bookings = await verifyCtx.Bookings.AsNoTracking()
            .Where(b => b.StudentProfileId == student.Id && b.ServiceId == service.Id)
            .ToListAsync();
        bookings.Should().ContainSingle();
        bookings[0].Id.Should().Be(oldHolding.Id);
        bookings[0].Status.Should().Be(BookingStatus.Cancelled);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_WhenServiceTermsUpdatedAndResumedWhileWaitingOnStudentLock_SnapshotsFreshTerms()
    {
        var (studentUser, student, _, tutor, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var oldHolding = await SendAsync(new CreateBookingCommand(service.Id));

        const decimal updatedPrice = 1_250_000m;
        const int updatedSessions = 8;
        const int updatedDuration = 90;

        var connString = Db.Database.GetConnectionString()!;
        var createPid = new BackendPidCaptureInterceptor();
        Task<BookingDto> createTask;

        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);

            var studentCurrentUser = new TestCurrentUserService();
            studentCurrentUser.Set(studentUser.Id, UserRole.Student);

            createTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(createPid).Options);
                using var scope = Factory.Services.CreateScope();
                var handler = new CreateBookingCommandHandler(
                    ctx,
                    scope.ServiceProvider.GetRequiredService<IClock>(),
                    studentCurrentUser,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    blockerPid,
                    () => [createPid.CurrentPid],
                    expectedWaiterCount: 1,
                    timeout: TimeSpan.FromSeconds(10),
                    createTask);

                // Pause, update price/sessions/duration, resume, and expire the old holding while A waits.
                await SendAsAsync(tutor.UserId, UserRole.Tutor, new PauseServiceCommand(service.Id));
                await SendAsAsync(tutor.UserId, UserRole.Tutor, new UpdateServiceCommand(
                    ServiceId: service.Id,
                    Title: null,
                    Description: null,
                    ShortDescription: null,
                    Tags: null,
                    LearningScope: null,
                    ExpectedOutcome: null,
                    TotalSessions: updatedSessions,
                    SessionDurationMinutes: updatedDuration,
                    Price: updatedPrice,
                    TrialLessonUrl: null,
                    TrialVideoUrl: null,
                    CoverImageUrl: null));
                await SendAsAsync(tutor.UserId, UserRole.Tutor, new ResumeServiceCommand(service.Id));

                await using var expireCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
                await expireCtx.Bookings
                    .Where(b => b.Id == oldHolding.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.HoldingExpiresAt, DateTime.UtcNow.AddMinutes(-5)));
            }
            finally
            {
                await lockTx.CommitAsync();
            }
        }

        var created = await createTask.WaitAsync(TimeSpan.FromSeconds(15));
        created.Id.Should().NotBe(oldHolding.Id);
        created.TotalPrice.Should().Be(updatedPrice);
        created.TotalSessions.Should().Be(updatedSessions);
        created.SessionDurationMinutes.Should().Be(updatedDuration);

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var persisted = await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        persisted.TotalPrice.Should().Be(updatedPrice);
        persisted.TotalSessions.Should().Be(updatedSessions);
        persisted.SessionDurationMinutes.Should().Be(updatedDuration);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_WhenActiveHoldingExistsAndServiceLaterPausedOrRepriced_ReturnsOriginalSnapshotUnchanged()
    {
        var (studentUser, student, _, tutor, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var original = await SendAsync(new CreateBookingCommand(service.Id));

        await SendAsAsync(tutor.UserId, UserRole.Tutor, new PauseServiceCommand(service.Id));
        await SendAsAsync(tutor.UserId, UserRole.Tutor, new UpdateServiceCommand(
            ServiceId: service.Id,
            Title: null,
            Description: null,
            ShortDescription: null,
            Tags: null,
            LearningScope: null,
            ExpectedOutcome: null,
            TotalSessions: 9,
            SessionDurationMinutes: 90,
            Price: 1_800_000m,
            TrialLessonUrl: null,
            TrialVideoUrl: null,
            CoverImageUrl: null));

        // While service is still paused, re-requesting CreateBooking returns the valid holding unchanged.
        var reusedWhilePaused = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));
        reusedWhilePaused.Id.Should().Be(original.Id);
        reusedWhilePaused.TotalPrice.Should().Be(original.TotalPrice);
        reusedWhilePaused.TotalSessions.Should().Be(original.TotalSessions);
        reusedWhilePaused.SessionDurationMinutes.Should().Be(original.SessionDurationMinutes);
        reusedWhilePaused.HoldingExpiresAt.Should().BeCloseTo(original.HoldingExpiresAt!.Value, TimeSpan.FromMilliseconds(1));

        // After resuming at the new price, the still-valid holding is STILL returned with its original locked terms.
        await SendAsAsync(tutor.UserId, UserRole.Tutor, new ResumeServiceCommand(service.Id));
        var reusedAfterReprice = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));
        reusedAfterReprice.Id.Should().Be(original.Id);
        reusedAfterReprice.TotalPrice.Should().Be(original.TotalPrice);
        reusedAfterReprice.TotalSessions.Should().Be(original.TotalSessions);
        reusedAfterReprice.SessionDurationMinutes.Should().Be(original.SessionDurationMinutes);
        reusedAfterReprice.HoldingExpiresAt.Should().BeCloseTo(original.HoldingExpiresAt!.Value, TimeSpan.FromMilliseconds(1));

        (await Db.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.ServiceId == service.Id))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_WhenPauseServiceHoldsUncommittedServiceUpdate_WaitsAndRejectsPausedService()
    {
        var (studentUser, student, _, tutor, _, service) = await SeedCheckoutScenarioAsync();
        var connString = Db.Database.GetConnectionString()!;
        var createPid = new BackendPidCaptureInterceptor();
        Task<BookingDto> createTask;

        // Hold an uncommitted UPDATE "Services" (Paused) — equivalent to PauseService mid-commit.
        await using (var pauseCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var pauseTx = await pauseCtx.Database.BeginTransactionAsync())
        {
            var svc = await pauseCtx.Services.SingleAsync(s => s.Id == service.Id);
            svc.Pause();
            await pauseCtx.SaveChangesAsync();
            var pausePid = await PostgresLockWaitHelper.GetBackendPidAsync(pauseCtx);

            var studentCurrentUser = new TestCurrentUserService();
            studentCurrentUser.Set(studentUser.Id, UserRole.Student);

            createTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(createPid).Options);
                using var scope = Factory.Services.CreateScope();
                var handler = new CreateBookingCommandHandler(
                    ctx,
                    scope.ServiceProvider.GetRequiredService<IClock>(),
                    studentCurrentUser,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    pausePid,
                    () => [createPid.CurrentPid],
                    expectedWaiterCount: 1,
                    timeout: TimeSpan.FromSeconds(10),
                    createTask);
            }
            finally
            {
                await pauseTx.CommitAsync();
            }
        }

        var act = async () => await createTask.WaitAsync(TimeSpan.FromSeconds(15));
        await act.Should().ThrowAsync<BadRequestException>();
        (await Db.Bookings.AsNoTracking().CountAsync(b => b.StudentProfileId == student.Id && b.ServiceId == service.Id))
            .Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateBooking_WhenWaitingOnServiceLock_NewBookingUsesPostWaitClockForCreatedAtAndFull15MinuteHold()
    {
        var (studentUser, _, _, _, _, service) = await SeedCheckoutScenarioAsync();
        var connString = Db.Database.GetConnectionString()!;
        var t0 = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        var t1 = t0.AddMinutes(2);
        var clock = new MutableClock(t0);
        var createPid = new BackendPidCaptureInterceptor();
        Task<BookingDto> createTask;

        // Hold an exclusive lock on Services from another connection so CreateBooking passes
        // StudentProfiles FOR UPDATE (reading holdCheckNow = t0) and blocks on Services FOR SHARE.
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Services\" WHERE \"Id\" = {service.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);

            var studentCurrentUser = new TestCurrentUserService();
            studentCurrentUser.Set(studentUser.Id, UserRole.Student);

            createTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(createPid).Options);
                using var scope = Factory.Services.CreateScope();
                var handler = new CreateBookingCommandHandler(
                    ctx,
                    clock,
                    studentCurrentUser,
                    scope.ServiceProvider.GetRequiredService<ITransactionLock>());
                return await handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    blockerPid,
                    () => [createPid.CurrentPid],
                    expectedWaiterCount: 1,
                    timeout: TimeSpan.FromSeconds(10),
                    createTask);

                // Advance clock by 2 minutes while CreateBooking is blocked waiting on Services FOR SHARE.
                clock.UtcNow = t1;
            }
            finally
            {
                await lockTx.CommitAsync();
            }
        }

        var created = await createTask.WaitAsync(TimeSpan.FromSeconds(15));

        // Assert exact post-wait timestamps (not merely HoldingExpiresAt - CreatedAt == 15m).
        created.CreatedAt.Should().Be(t1);
        created.HoldingExpiresAt.Should().Be(t1.AddMinutes(15));

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var persisted = await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.Id);
        persisted.CreatedAt.Should().Be(t1);
        persisted.HoldingExpiresAt.Should().Be(t1.AddMinutes(15));
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task InitiatePayment_WhenPayBookingFromWalletHoldsBeforeCommit_WaitsThenRejectsWithoutPendingTxOrLink()
    {
        var (studentUser, _, studentWallet, _, _, service) = await SeedCheckoutScenarioAsync(walletBalance: 2_000_000m);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));

        var connString = Db.Database.GetConnectionString()!;
        var payPid = new BackendPidCaptureInterceptor();
        var payCommitGate = new TransactionCommittingGateInterceptor();
        var initiatePid = new BackendPidCaptureInterceptor();
        var countingGateway = new CountingPaymentGateway();

        var studentCurrentUser = new TestCurrentUserService();
        studentCurrentUser.Set(studentUser.Id, UserRole.Student);

        var payTask = Task.Run(async () =>
        {
            await using var ctx = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseNpgsql(connString)
                    .AddInterceptors(payPid, payCommitGate)
                    .Options);
            using var scope = Factory.Services.CreateScope();
            var handler = new PayBookingFromWalletCommandHandler(
                new RecordingEmailSender().CreateService(ctx),
                ctx,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                studentCurrentUser,
                new EnrollmentActivationService(ctx, scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TutorHub.Application.Options.PlatformFeeOptions>>()),
                NullLogger<PayBookingFromWalletCommandHandler>.Instance,
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            return await handler.Handle(new PayBookingFromWalletCommand(booking.Id), CancellationToken.None);
        });

        Task<PaymentRedirectDto>? initiateTask = null;
        try
        {
            // Hold PayBookingFromWallet right before COMMIT while it holds Bookings FOR UPDATE.
            await payCommitGate.Arrived.WaitAsync(TimeSpan.FromSeconds(10));

            initiateTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(initiatePid)
                        .Options);
                using var scope = Factory.Services.CreateScope();
                var handler = ActivatorUtilities.CreateInstance<InitiatePaymentCommandHandler>(
                    scope.ServiceProvider,
                    ctx,
                    countingGateway,
                    scope.ServiceProvider.GetRequiredService<IClock>(),
                    studentCurrentUser);
                return await handler.Handle(new InitiatePaymentCommand(booking.Id, "127.0.0.1"), CancellationToken.None);
            });

            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db,
                payPid.CurrentPid,
                () => [initiatePid.CurrentPid],
                expectedWaiterCount: 1,
                timeout: TimeSpan.FromSeconds(10),
                payTask,
                initiateTask);
        }
        finally
        {
            payCommitGate.Release();
        }

        await payTask.WaitAsync(TimeSpan.FromSeconds(15));
        var act = async () => await initiateTask!.WaitAsync(TimeSpan.FromSeconds(15));
        await act.Should().ThrowAsync<ConflictException>();

        countingGateway.CreateRedirectCalls.Should().Be(0);

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var txs = await verifyCtx.Transactions.AsNoTracking().Where(t => t.BookingId == booking.Id).ToListAsync();
        txs.Should().ContainSingle();
        txs[0].Status.Should().Be(TransactionStatus.Held);
        (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(w => w.WalletId == studentWallet.Id && w.ReferenceId == booking.Id))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task InitiatePayment_WhenCancelBookingHoldsBeforeCommit_WaitsThenRejectsWithoutPendingTxOrLink()
    {
        var (studentUser, _, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));

        var connString = Db.Database.GetConnectionString()!;
        var cancelPid = new BackendPidCaptureInterceptor();
        var cancelCommitGate = new TransactionCommittingGateInterceptor();
        var initiatePid = new BackendPidCaptureInterceptor();
        var countingGateway = new CountingPaymentGateway();

        var studentCurrentUser = new TestCurrentUserService();
        studentCurrentUser.Set(studentUser.Id, UserRole.Student);

        var cancelTask = Task.Run(async () =>
        {
            await using var ctx = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseNpgsql(connString)
                    .AddInterceptors(cancelPid, cancelCommitGate)
                    .Options);
            using var scope = Factory.Services.CreateScope();
            var handler = new CancelBookingCommandHandler(
                ctx,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                studentCurrentUser,
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            return await handler.Handle(new CancelBookingCommand(booking.Id, "Cancel before VNPay"), CancellationToken.None);
        });

        Task<PaymentRedirectDto>? initiateTask = null;
        try
        {
            await cancelCommitGate.Arrived.WaitAsync(TimeSpan.FromSeconds(10));

            initiateTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(initiatePid)
                        .Options);
                using var scope = Factory.Services.CreateScope();
                var handler = ActivatorUtilities.CreateInstance<InitiatePaymentCommandHandler>(
                    scope.ServiceProvider,
                    ctx,
                    countingGateway,
                    scope.ServiceProvider.GetRequiredService<IClock>(),
                    studentCurrentUser);
                return await handler.Handle(new InitiatePaymentCommand(booking.Id, "127.0.0.1"), CancellationToken.None);
            });

            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db,
                cancelPid.CurrentPid,
                () => [initiatePid.CurrentPid],
                expectedWaiterCount: 1,
                timeout: TimeSpan.FromSeconds(10),
                cancelTask,
                initiateTask);
        }
        finally
        {
            cancelCommitGate.Release();
        }

        await cancelTask.WaitAsync(TimeSpan.FromSeconds(15));
        var act = async () => await initiateTask!.WaitAsync(TimeSpan.FromSeconds(15));
        await act.Should().ThrowAsync<ConflictException>();

        countingGateway.CreateRedirectCalls.Should().Be(0);

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyCtx.Transactions.AsNoTracking().CountAsync(t => t.BookingId == booking.Id)).Should().Be(0);
        (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(0);
        (await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Cancelled);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task InitiatePayment_WhenHoldingExpiresWhileWaitingOnBookingLock_RejectsWithoutPendingTxOrLink()
    {
        var (studentUser, _, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));

        var expiry = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        await Db.Bookings
            .Where(b => b.Id == booking.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.HoldingExpiresAt, expiry));

        var connString = Db.Database.GetConnectionString()!;
        var initiatePid = new BackendPidCaptureInterceptor();
        var countingGateway = new CountingPaymentGateway();
        var clock = new MutableClock(expiry.AddSeconds(-1));
        var studentCurrentUser = new TestCurrentUserService();
        studentCurrentUser.Set(studentUser.Id, UserRole.Student);

        Task<PaymentRedirectDto> initiateTask;
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {booking.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);

            initiateTask = Task.Run(async () =>
            {
                await using var ctx = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(initiatePid)
                        .Options);
                using var scope = Factory.Services.CreateScope();
                var handler = ActivatorUtilities.CreateInstance<InitiatePaymentCommandHandler>(
                    scope.ServiceProvider,
                    ctx,
                    countingGateway,
                    clock,
                    studentCurrentUser);
                return await handler.Handle(new InitiatePaymentCommand(booking.Id, "127.0.0.1"), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    blockerPid,
                    () => [initiatePid.CurrentPid],
                    expectedWaiterCount: 1,
                    timeout: TimeSpan.FromSeconds(10),
                    initiateTask);
                clock.UtcNow = expiry.AddSeconds(2);
            }
            finally
            {
                await lockTx.CommitAsync();
            }
        }

        var act = async () => await initiateTask.WaitAsync(TimeSpan.FromSeconds(15));
        await act.Should().ThrowAsync<BadRequestException>();

        countingGateway.CreateRedirectCalls.Should().Be(0);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == booking.Id)).Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task InitiatePayment_ValidAttemptsBeforeWalletPayment_IssueLinksAndLateIpnTriggersSingleEnrollmentWithRefund()
    {
        var (studentUser, _, studentWallet, tutor, _, service) = await SeedCheckoutScenarioAsync(walletBalance: 2_000_000m);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));

        // Multiple valid gateway attempts before payment remain allowed and produce distinct merchant references.
        var attempt1 = await SendAsAsync(studentUser.Id, UserRole.Student, new InitiatePaymentCommand(booking.Id, "127.0.0.1"));
        var attempt2 = await SendAsAsync(studentUser.Id, UserRole.Student, new InitiatePaymentCommand(booking.Id, "127.0.0.1"));
        attempt1.PaymentUrl.Should().NotBeNullOrWhiteSpace();
        attempt2.PaymentUrl.Should().NotBeNullOrWhiteSpace();
        attempt1.MerchantReference.Should().NotBe(attempt2.MerchantReference);

        // Wallet payment succeeds first and activates the single enrollment.
        await SendAsAsync(studentUser.Id, UserRole.Student, new PayBookingFromWalletCommand(booking.Id));

        // Earlier issued VNPay link still settles cleanly as a duplicate capture requiring refund (no double enrollment/ledger).
        var attempt1Tx = await Db.Transactions.AsNoTracking().SingleAsync(t => t.PaymentGatewayRef == attempt1.MerchantReference);
        var ack = await DispatchWebhookInFreshScopeAsync(BuildSuccessIpn(attempt1Tx, txnNo: "77889900"));
        ack.Code.Should().Be("00");

        var connString = Db.Database.GetConnectionString()!;
        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(w => w.WalletId == studentWallet.Id && w.ReferenceId == booking.Id))
            .Should().Be(1);
        var tutorWallet = await verifyCtx.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutor.UserId);
        tutorWallet.PendingBalance.Should().Be(service.Price);
        (await verifyCtx.Transactions.AsNoTracking().CountAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund && t.SettlementRequired))
            .Should().Be(1);
    }

    private sealed class MutableClock(DateTime initial) : IClock
    {
        public DateTime UtcNow { get; set; } = initial;
    }

    private sealed class CountingPaymentGateway : IPaymentGateway
    {
        private int _createRedirectCalls;
        public int CreateRedirectCalls => Volatile.Read(ref _createRedirectCalls);

        public string CreateRedirect(PaymentRedirectRequest request)
        {
            Interlocked.Increment(ref _createRedirectCalls);
            return $"https://sandbox.test/pay?ref={request.MerchantReference}";
        }

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters) =>
            throw new NotSupportedException();

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome) =>
            throw new NotSupportedException();
    }

    private sealed class TransactionCommittingGateInterceptor : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Arrived => _arrived.Task;
        public void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            _arrived.TrySetResult();
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return result;
        }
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
