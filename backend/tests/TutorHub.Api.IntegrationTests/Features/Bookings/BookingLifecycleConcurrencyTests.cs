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
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Bookings.GetBookingById;
using TutorHub.Application.Features.Bookings.GetMyBookings;
using TutorHub.Application.Features.Enrollments.Common;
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
/// PostgreSQL booking lifecycle invariants:
/// CreateBooking (RM13 active-holding reuse + lazy profile),
/// CancelBooking (CancelledBy.Admin + late VNPay IPN refund),
/// and soft-deleted Subject fallbacks.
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
    public async Task CreateBooking_RepeatedRequestsWithoutIdempotencyKey_ProduceSingleActiveHolding()
    {
        var (studentUser, student, _, _, _, service) = await SeedCheckoutScenarioAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);

        using var client = Factory.CreateClient();
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(studentUser);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        async Task<Guid> PostBookingAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/bookings")
            {
                Content = JsonContent.Create(new { serviceId = service.Id })
            };
            var res = await client.SendAsync(req);
            res.StatusCode.Should().Be(HttpStatusCode.Created);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        }

        // Repeated request returns the same active Holding booking without duplicates.
        var firstId = await PostBookingAsync();
        var replayedId = await PostBookingAsync();
        replayedId.Should().Be(firstId);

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
    public async Task CreateBooking_ConcurrentRequestsForLegacyStudentWithoutProfile_ConvergeOnSingleProfile()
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

        results.Should().OnlyContain(r => r.ServiceId == service.Id && r.Status == BookingStatus.Holding);
        (await Db.StudentProfiles.AsNoTracking().CountAsync(sp => sp.UserId == legacyStudent.Id)).Should().Be(1);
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
