using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// C5 regression: a successful payment webhook arriving after hold expiry/cancellation
/// must never swallow captured money.
/// </summary>
public class LatePaymentWebhookTests : IntegrationTestBase
{
    public LatePaymentWebhookTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Booking Booking, Transaction Tx)> SeedNonHoldingBookingAsync(
        BookingStatus status, CancelledBy cancelledBy)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var dto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == dto.Id);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Amount = booking.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Held,
            PaymentGatewayRef = $"REF-{booking.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(tx);

        var now = DateTime.UtcNow;
        switch (status)
        {
            case BookingStatus.Holding:
                break;
            case BookingStatus.Paid:
                booking.MarkPaid(now);
                break;
            case BookingStatus.Expired:
                booking.Expire(now);
                break;
            case BookingStatus.Cancelled:
                var actor = cancelledBy == CancelledBy.Tutor ? CancelledBy.System : cancelledBy;
                booking.Cancel(actor, cancelledBy == CancelledBy.System ? "HoldingExpired" : "cancelled by actor", now);
                booking.CancelledBy = cancelledBy;
                break;
        }

        await Db.SaveChangesAsync();
        return (booking, tx);
    }

    private HandlePaymentWebhookCommandHandler CreateHandler() => new(
        Emails.CreateService(Db),
        Db,
        StubIntegrationClock.Instance,
        new AlwaysValidPaymentGateway(),
        Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
        Scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
        NullLogger<HandlePaymentWebhookCommandHandler>.Instance);

    private static Dictionary<string, string> BuildSuccessIpn(Transaction tx) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["vnp_TmnCode"] = "TESTTMN",
        ["vnp_CurrCode"] = "VND",
        ["vnp_TxnRef"] = tx.PaymentGatewayRef!,
        ["vnp_ResponseCode"] = "00",
        ["vnp_TransactionStatus"] = "00",
        ["vnp_TransactionNo"] = "987654321",
        ["vnp_Amount"] = (tx.Amount * 100m).ToString(CultureInfo.InvariantCulture),
        ["vnp_SecureHash"] = "dummy"
    };

    [Fact]
    public async Task LateSuccessIpn_OnSystemExpiredBooking_RevivesAndActivates()
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(BookingStatus.Cancelled, CancelledBy.System);

        var result = await CreateHandler().Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx)), CancellationToken.None);

        result.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().FirstAsync(b => b.Id == booking.Id);
        freshBooking.Status.Should().Be(BookingStatus.Paid);

        var enrollment = await Db.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .FirstOrDefaultAsync(e => e.BookingId == booking.Id);
        enrollment.Should().NotBeNull();
        enrollment!.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.Sessions.Should().HaveCount(3);
    }

    [Fact]
    public async Task LateSuccessIpn_OnStudentCancelledBooking_RecordsPendingRefund()
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(BookingStatus.Cancelled, CancelledBy.Student);

        var result = await CreateHandler().Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx)), CancellationToken.None);

        result.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().FirstAsync(b => b.Id == booking.Id);
        freshBooking.Status.Should().Be(BookingStatus.Cancelled);

        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id)).Should().BeFalse();

        var refund = await Db.Transactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund);
        refund.Should().NotBeNull();
        refund!.Amount.Should().Be(900_000m);
        refund.Status.Should().Be(TransactionStatus.Pending);
        refund.SettlementRequired.Should().BeTrue();
    }

    [Fact]
    public async Task LateSuccessIpn_OnAlreadyPaidBooking_IsIdempotent()
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(BookingStatus.Paid, CancelledBy.System);

        var result = await CreateHandler().Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx)), CancellationToken.None);

        result.Code.Should().Be("02");
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id)).Should().BeFalse();
        (await Db.Transactions.AsNoTracking().AnyAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund)).Should().BeFalse();
    }

    [Fact]
    public async Task LateSuccessIpn_ForUnpaidGatewayAttempt_AfterWalletPayment_RequiresRefund()
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(BookingStatus.Paid, CancelledBy.System);
        tx.Status = TransactionStatus.Pending;
        await Db.SaveChangesAsync();
        var parameters = BuildSuccessIpn(tx);

        var result = await CreateHandler().Handle(
            new HandlePaymentWebhookCommand(parameters), CancellationToken.None);

        result.Code.Should().Be("00");
        var refund = await Db.Transactions.AsNoTracking().SingleAsync(t =>
            t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund);
        refund.SettlementRequired.Should().BeTrue();
        refund.Amount.Should().Be(tx.Amount);

        var duplicate = await CreateHandler().Handle(
            new HandlePaymentWebhookCommand(parameters), CancellationToken.None);
        duplicate.Code.Should().Be("02");
        (await Db.Transactions.AsNoTracking().CountAsync(t =>
            t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund)).Should().Be(1);
    }

    [Fact]
    public async Task StudentCancellation_PreservesGatewayReference_ForLateRefund()
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(BookingStatus.Holding, CancelledBy.Student);
        tx.Status = TransactionStatus.Pending;
        await Db.SaveChangesAsync();
        var parameters = BuildSuccessIpn(tx);

        await SendAsync(new CancelBookingCommand(booking.Id, "Changed plans"));
        Db.ChangeTracker.Clear();

        var result = await CreateHandler().Handle(
            new HandlePaymentWebhookCommand(parameters), CancellationToken.None);

        result.Code.Should().Be("00");
        (await Db.Transactions.AsNoTracking().CountAsync(t =>
            t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund)).Should().Be(1);
    }

    [Fact]
    public async Task Timeout_KeepsGatewayAttempt_AndLateSuccessRevivesBooking()
    {
        var (booking, payment) = await SeedNonHoldingBookingAsync(BookingStatus.Holding, CancelledBy.System);
        booking.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync();

        var timeout = new ProcessBookingTimeoutsCommandHandler(
            Db, NullLogger<ProcessBookingTimeoutsCommandHandler>.Instance, StubIntegrationClock.Instance);
        (await timeout.Handle(new ProcessBookingTimeoutsCommand(), CancellationToken.None)).Should().BeGreaterThan(0);
        Db.ChangeTracker.Clear();

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id))
            .Status.Should().Be(BookingStatus.Expired);

        (await Db.Transactions.AsNoTracking().SingleAsync(t => t.Id == payment.Id))
            .Status.Should().Be(TransactionStatus.Held);
        var result = await CreateHandler().Handle(
            new HandlePaymentWebhookCommand(BuildSuccessIpn(payment)), CancellationToken.None);
        result.Code.Should().Be("00");
        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id))
            .Status.Should().Be(BookingStatus.Paid);
    }

    [Fact]
    public async Task LegacyFailedAttempt_LateCaptureCreatesNewImmutablePaymentRow()
    {
        var (booking, payment) = await SeedNonHoldingBookingAsync(BookingStatus.Cancelled, CancelledBy.System);
        payment.Status = TransactionStatus.Failed;
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var callback = new HandlePaymentWebhookCommand(BuildSuccessIpn(payment));
        (await CreateHandler().Handle(callback, CancellationToken.None)).Code.Should().Be("00");
        (await CreateHandler().Handle(callback, CancellationToken.None)).Code.Should().Be("02");

        var attempts = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Type == TransactionType.BookingPayment)
            .ToListAsync();
        attempts.Should().HaveCount(2);
        attempts.Should().ContainSingle(t => t.Id == payment.Id && t.Status == TransactionStatus.Failed);
        attempts.Should().ContainSingle(t => t.Id != payment.Id && t.Status == TransactionStatus.Held);
    }

    [Fact]
    public async Task ConcurrentGatewayCaptures_ActivateOnce_AndRecordSecondRefund()
    {
        var (booking, first) = await SeedNonHoldingBookingAsync(BookingStatus.Holding, CancelledBy.System);
        first.Status = TransactionStatus.Pending;
        var second = new Transaction
        {
            Id = Guid.NewGuid(), BookingId = booking.Id, Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending, Amount = first.Amount,
            PaymentGatewayRef = $"REF2-{booking.Id:N}", CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(second);
        await Db.SaveChangesAsync();

        async Task<PaymentWebhookAck> ProcessAsync(Transaction payment)
        {
            using var scope = Factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();
            var handler = new HandlePaymentWebhookCommandHandler(
                new RecordingEmailSender().CreateService(context),
                context, StubIntegrationClock.Instance, new AlwaysValidPaymentGateway(),
                scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
                scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
                NullLogger<HandlePaymentWebhookCommandHandler>.Instance);
            return await handler.Handle(
                new HandlePaymentWebhookCommand(BuildSuccessIpn(payment)), CancellationToken.None);
        }

        var connString = Db.Database.GetConnectionString()!;
        Task<PaymentWebhookAck> firstTask;
        Task<PaymentWebhookAck> secondTask;
        await using (var blockerCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var blocker = await blockerCtx.Database.BeginTransactionAsync())
        {
            await blockerCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {booking.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(blockerCtx);

            firstTask = Task.Run(() => ProcessAsync(first));
            secondTask = Task.Run(() => ProcessAsync(second));
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, blockerPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), firstTask, secondTask);
            }
            finally
            {
                await blocker.CommitAsync();
            }
        }

        (await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(15))).Should().OnlyContain(a => a.Code == "00");
        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == booking.Id &&
            t.Type == TransactionType.StudentRefund && t.SettlementRequired)).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task BookingWebhook_LocksOnlyBooking_NotTransaction_AndSurvivesBarrieredDuplicateAndTimeoutRaces()
    {
        var connString = Db.Database.GetConnectionString()!;

        // Part 1: Verify via SQL interceptor that HandleBookingWebhookAsync locks Bookings FOR UPDATE
        //         and does NOT issue a redundant FOR UPDATE on Transactions.
        var (booking1, tx1) = await SeedNonHoldingBookingAsync(BookingStatus.Holding, CancelledBy.System);
        tx1.Status = TransactionStatus.Pending;
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var recorder = new SqlCommandRecorder();
        var recordedOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(recorder)
            .Options;
        await using (var recordedCtx = new AppDbContext(recordedOpts, clock: StubIntegrationClock.Instance))
        {
            var activation = new EnrollmentActivationService(
                recordedCtx,
                Scope.ServiceProvider.GetRequiredService<IOptions<PlatformFeeOptions>>());
            var handler = new HandlePaymentWebhookCommandHandler(
                new RecordingEmailSender().CreateService(recordedCtx),
                recordedCtx,
                StubIntegrationClock.Instance,
                new AlwaysValidPaymentGateway(),
                activation,
                new AuditLogService(recordedCtx, new HttpContextAccessor(), StubIntegrationClock.Instance),
                NullLogger<HandlePaymentWebhookCommandHandler>.Instance);

            var ack = await handler.Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx1)), CancellationToken.None);
            ack.Code.Should().Be("00");
        }

        recorder.Commands.Count(sql =>
            sql.Contains("FROM \"Bookings\"", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        recorder.Commands.Count(sql =>
            sql.Contains("FROM \"Transactions\"", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)).Should().Be(0);

        // Part 2: Barriered IPN racing ProcessBookingTimeouts on an expired Holding booking ->
        //         regardless of order, booking ends Paid with exactly 1 Enrollment and 0 lost payments.
        var (booking2, tx2) = await SeedNonHoldingBookingAsync(BookingStatus.Holding, CancelledBy.System);
        tx2.Status = TransactionStatus.Pending;
        booking2.HoldingExpiresAt = StubIntegrationClock.Instance.UtcNow.AddMinutes(-5);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        await using (var blockerCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var blockerTx = await blockerCtx.Database.BeginTransactionAsync())
        {
            await blockerCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {booking2.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(blockerCtx);

            var ipnTask = Task.Run(async () =>
            {
                using var scope = Factory.Services.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var handler = new HandlePaymentWebhookCommandHandler(
                    new RecordingEmailSender().CreateService(ctx),
                    ctx,
                    StubIntegrationClock.Instance,
                    new AlwaysValidPaymentGateway(),
                    scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
                    scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
                    NullLogger<HandlePaymentWebhookCommandHandler>.Instance);
                return await handler.Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx2)), CancellationToken.None);
            });

            var timeoutTask = Task.Run(async () =>
            {
                using var scope = Factory.Services.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var handler = new ProcessBookingTimeoutsCommandHandler(
                    ctx,
                    NullLogger<ProcessBookingTimeoutsCommandHandler>.Instance,
                    StubIntegrationClock.Instance);
                return await handler.Handle(new ProcessBookingTimeoutsCommand(), CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, blockerPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), ipnTask, timeoutTask);
            }
            finally
            {
                await blockerTx.CommitAsync();
            }

            var ack = await ipnTask.WaitAsync(TimeSpan.FromSeconds(15));
            await timeoutTask.WaitAsync(TimeSpan.FromSeconds(15));
            ack.Code.Should().Be("00");
        }

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking2.Id)).Status.Should().Be(BookingStatus.Paid);
        (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking2.Id)).Should().Be(1);
        (await verifyCtx.Transactions.AsNoTracking().CountAsync(t => t.BookingId == booking2.Id && t.Type == TransactionType.StudentRefund)).Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateRefund_NotificationTargetsExistingContractOrPaymentHistory(bool hasEnrollment)
    {
        var (booking, tx) = await SeedNonHoldingBookingAsync(hasEnrollment ? BookingStatus.Paid : BookingStatus.Cancelled, CancelledBy.Student);
        Guid? enrollmentId = null;
        if (hasEnrollment)
        {
            tx.Status = TransactionStatus.Pending;
            var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>()
                .ActivateAsync(booking, DateTime.UtcNow);
            enrollmentId = enrollment.Id;
            await Db.SaveChangesAsync();
        }
        await CreateHandler().Handle(new HandlePaymentWebhookCommand(BuildSuccessIpn(tx)), CancellationToken.None);
        var refund = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund);
        SetCurrentUser(booking.StudentProfile.UserId, UserRole.Student);
        var notification = await Db.Notifications.SingleAsync(n => n.UserId == booking.StudentProfile.UserId && n.Type == "RefundCreated");
        var expected = hasEnrollment ? $"/student/enrollments/{enrollmentId}" : $"/student/wallet?tab=payments&bookingId={booking.Id}";
        notification.DeepLink.Should().Be(expected);
        (await SendAsync(new TutorHub.Application.Features.Notifications.GetNotification.GetNotificationQuery(notification.Id))).DeepLink.Should().Be(expected);

        var admin = await Db.Users.AsNoTracking().FirstAsync(u => u.Role == UserRole.Admin);
        foreach (var outcome in new[] { TransactionStatus.Failed, TransactionStatus.Succeeded })
        {
            SetCurrentUser(admin.Id, UserRole.Admin);
            await SendAsync(new TutorHub.Application.Features.Disputes.AdminProcessRefundCallback.AdminProcessRefundCallbackCommand(
                refund.Id, outcome, $"settlement-{Guid.NewGuid():N}", outcome == TransactionStatus.Failed ? "Bank unavailable" : null));
            SetCurrentUser(booking.StudentProfile.UserId, UserRole.Student);
            var type = outcome == TransactionStatus.Succeeded ? "RefundCompleted" : "RefundFailed";
            var notice = await Db.Notifications.AsNoTracking()
                .SingleAsync(n => n.UserId == booking.StudentProfile.UserId && n.Type == type);
            notice.DeepLink.Should().Be(expected);
            (await SendAsync(new TutorHub.Application.Features.Notifications.GetNotification.GetNotificationQuery(notice.Id))).DeepLink.Should().Be(expected);
        }
    }

    private sealed class AlwaysValidPaymentGateway : IPaymentGateway
    {
        public string CreateRedirect(PaymentRedirectRequest request) => "https://sandbox.test/pay";

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters)
        {
            parameters.TryGetValue("vnp_TxnRef", out var txnRef);
            parameters.TryGetValue("vnp_Amount", out var amountStr);
            parameters.TryGetValue("vnp_TransactionNo", out var transactionNo);
            // Mirror VnPayPaymentGateway so the fake cannot hide contract drift.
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

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome)
        {
            return outcome switch
            {
                PaymentWebhookOutcome.Success => new PaymentWebhookAck("00", "Confirm Success"),
                PaymentWebhookOutcome.Duplicate => new PaymentWebhookAck("02", "Order already confirmed"),
                PaymentWebhookOutcome.NotFound => new PaymentWebhookAck("01", "Order not found"),
                PaymentWebhookOutcome.InvalidAmount => new PaymentWebhookAck("04", "Invalid amount"),
                PaymentWebhookOutcome.InvalidSignature => new PaymentWebhookAck("97", "Invalid Checksum"),
                _ => new PaymentWebhookAck("99", "Invalid Request"),
            };
        }
    }
}

/// <summary>
/// Canonical happy-path payment webhook: a Holding booking plus its pre-allocated
/// gateway attempt, then a successful IPN, activates the enrollment with the
/// GROSS escrow amount.
/// </summary>
public class PaymentWebhookFlowTests : IntegrationTestBase
{
    public PaymentWebhookFlowTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task SuccessIpn_OnHoldingBooking_ActivatesEnrollmentWithGrossEscrow()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var dto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == dto.Id);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Amount = booking.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Held,
            PaymentGatewayRef = $"REF-{booking.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(tx);
        await Db.SaveChangesAsync();

        var handler = new HandlePaymentWebhookCommandHandler(
            new RecordingEmailSender().CreateService(Db),
            Db,
            StubIntegrationClock.Instance,
            new AlwaysValidPaymentGateway(),
            Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
            Scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
            NullLogger<HandlePaymentWebhookCommandHandler>.Instance);

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_TmnCode"] = "TESTTMN",
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = tx.PaymentGatewayRef!,
            ["vnp_ResponseCode"] = "00",
            ["vnp_TransactionStatus"] = "00",
            ["vnp_TransactionNo"] = "555000111",
            ["vnp_Amount"] = (tx.Amount * 100m).ToString(CultureInfo.InvariantCulture),
            ["vnp_SecureHash"] = "dummy"
        };

        var result = await handler.Handle(new HandlePaymentWebhookCommand(parameters), CancellationToken.None);

        result.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().FirstAsync(b => b.Id == booking.Id);
        freshBooking.Status.Should().Be(BookingStatus.Paid);

        var enrollment = await Db.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .FirstAsync(e => e.BookingId == booking.Id);
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.Sessions.Should().HaveCount(3);

        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == tutor.Id);
        wallet.PendingBalance.Should().Be(900_000m);

        var types = await Db.Notifications.AsNoTracking()
            .Where(n => n.DeepLink != null && n.DeepLink.EndsWith(enrollment.Id.ToString()))
            .Select(n => n.Type).ToListAsync();
        types.Should().BeEquivalentTo("PaymentSucceeded", "EnrollmentActivated");
    }

    private sealed class AlwaysValidPaymentGateway : IPaymentGateway
    {
        public string CreateRedirect(PaymentRedirectRequest request) => "https://sandbox.test/pay";

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters)
        {
            parameters.TryGetValue("vnp_TxnRef", out var txnRef);
            parameters.TryGetValue("vnp_Amount", out var amountStr);
            parameters.TryGetValue("vnp_TransactionNo", out var transactionNo);
            // Mirror VnPayPaymentGateway so the fake cannot hide contract drift.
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

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome)
        {
            return outcome switch
            {
                PaymentWebhookOutcome.Success => new PaymentWebhookAck("00", "Confirm Success"),
                PaymentWebhookOutcome.Duplicate => new PaymentWebhookAck("02", "Order already confirmed"),
                PaymentWebhookOutcome.NotFound => new PaymentWebhookAck("01", "Order not found"),
                PaymentWebhookOutcome.InvalidAmount => new PaymentWebhookAck("04", "Invalid amount"),
                PaymentWebhookOutcome.InvalidSignature => new PaymentWebhookAck("97", "Invalid Checksum"),
                _ => new PaymentWebhookAck("99", "Invalid Request"),
            };
        }
    }
}

/// <summary>
/// a declined payment must be acknowledged (VNPay retries otherwise) without
/// moving any money — no enrollment, no escrow, and the gateway attempt stays
/// unsettled so the 15-minute hold can still expire normally.
/// </summary>
public class PaymentWebhookFailureTests : IntegrationTestBase
{
    public PaymentWebhookFailureTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task FailedIpn_OnHoldingBooking_LeavesHoldIntactAndIsAcknowledged()
    {
        // Arrange
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings.FirstAsync(b => b.Id == bookingDto.Id);

        var paymentAttempt = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Amount = booking.TotalPrice,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Pending,
            PaymentGatewayRef = $"REF-{booking.Id:N}",
            CreatedAt = DateTime.UtcNow
        };
        Db.Transactions.Add(paymentAttempt);
        await Db.SaveChangesAsync();

        var handler = new HandlePaymentWebhookCommandHandler(
            new RecordingEmailSender().CreateService(Db),
            Db,
            StubIntegrationClock.Instance,
            new DecliningPaymentGateway(),
            Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>(),
            Scope.ServiceProvider.GetRequiredService<IAuditLogService>(),
            NullLogger<HandlePaymentWebhookCommandHandler>.Instance);

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_TmnCode"] = "TESTTMN",
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = paymentAttempt.PaymentGatewayRef!,
            ["vnp_ResponseCode"] = "24",
            ["vnp_TransactionStatus"] = "02",
            ["vnp_TransactionNo"] = "555000222",
            ["vnp_Amount"] = (paymentAttempt.Amount * 100m).ToString(CultureInfo.InvariantCulture),
            ["vnp_SecureHash"] = "dummy"
        };

        // Act
        var result = await handler.Handle(new HandlePaymentWebhookCommand(parameters), CancellationToken.None);

        // Assert: acknowledged (VNPay must not keep retrying) but nothing moved.
        result.Code.Should().Be("00");

        var freshBooking = await Db.Bookings.AsNoTracking().FirstAsync(b => b.Id == booking.Id);
        freshBooking.Status.Should().Be(BookingStatus.Holding);

        var freshAttempt = await Db.Transactions.AsNoTracking().FirstAsync(t => t.Id == paymentAttempt.Id);
        freshAttempt.Status.Should().Be(TransactionStatus.Pending);

        // FR-PAY-004: the decline itself must still be traceable even though the
        // attempt stays Pending (so a later verified success can settle it).
        var declined = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "PaymentAttemptDeclined" && a.EntityId == paymentAttempt.Id.ToString())
            .ToListAsync();
        declined.Should().ContainSingle();
        declined[0].NewValuesJson.Should().Contain("\"gatewayResponseCode\":\"24\"");

        var activated = await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id);
        activated.Should().BeFalse("a declined payment must never activate an enrollment");

        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == tutor.Id);
        wallet.PendingBalance.Should().Be(0m, "escrow is only funded by a verified successful payment");
        wallet.AvailableBalance.Should().Be(1_000_000m);
    }

    private sealed class DecliningPaymentGateway : IPaymentGateway
    {
        public string CreateRedirect(PaymentRedirectRequest request) => "https://sandbox.test/pay";

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters)
        {
            parameters.TryGetValue("vnp_TxnRef", out var txnRef);
            parameters.TryGetValue("vnp_Amount", out var amountStr);
            parameters.TryGetValue("vnp_TransactionNo", out var transactionNo);
            // Mirror VnPayPaymentGateway: the raw response code is part of the parsed
            // contract, so a fake that drops it would hide a real traceability gap.
            parameters.TryGetValue("vnp_ResponseCode", out var responseCode);
            decimal.TryParse(amountStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var rawAmount);

            return new PaymentCallbackResult(
                IsVerified: true,
                Error: null,
                MerchantReference: txnRef,
                Amount: rawAmount / 100m,
                IsSuccessful: false,
                ProviderTransactionId: transactionNo,
                GatewayResponseCode: responseCode);
        }

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome)
        {
            return outcome switch
            {
                PaymentWebhookOutcome.Success => new PaymentWebhookAck("00", "Confirm Success"),
                PaymentWebhookOutcome.Duplicate => new PaymentWebhookAck("02", "Order already confirmed"),
                PaymentWebhookOutcome.NotFound => new PaymentWebhookAck("01", "Order not found"),
                PaymentWebhookOutcome.InvalidAmount => new PaymentWebhookAck("04", "Invalid amount"),
                PaymentWebhookOutcome.InvalidSignature => new PaymentWebhookAck("97", "Invalid Checksum"),
                _ => new PaymentWebhookAck("99", "Invalid Request"),
            };
        }
    }
}
