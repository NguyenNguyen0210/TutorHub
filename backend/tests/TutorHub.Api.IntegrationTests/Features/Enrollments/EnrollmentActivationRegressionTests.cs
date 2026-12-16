using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Notifications.EventHandlers;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Services.CreateService;
using TutorHub.Application.Features.Services.PublishService;
using TutorHub.Application.Features.Services.UpdateService;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Payments.VnPay;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Lesson 5.4 regression tests against real PostgreSQL:
/// - Consolidated activation notifications (1 student + 1 tutor, no StudentWalletPaymentSucceeded spam)
/// - PendingBalance append-only WalletTransaction ledger entries (EscrowHoldCredit / EscrowReleaseDebit)
/// - Missing Tutor wallet fails cleanly & rolls back so VNPay IPN retry succeeds after repair
/// - Service Create / Update / Publish enforce positive per-session prices (Price >= TotalSessions)
/// </summary>
public class EnrollmentActivationRegressionTests : IntegrationTestBase
{
    public EnrollmentActivationRegressionTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private string SignedIpnUrl(string reference, decimal amount = 900_000m, string transactionNo = "540001")
    {
        var options = Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value;
        var parameters = new VnPayLibrary();
        parameters.AddRequestData("vnp_TmnCode", options.TmnCode);
        parameters.AddRequestData("vnp_CurrCode", "VND");
        parameters.AddRequestData("vnp_TxnRef", reference);
        parameters.AddRequestData("vnp_Amount", VnPayLibrary.FormatMinorUnits(amount));
        parameters.AddRequestData("vnp_ResponseCode", "00");
        parameters.AddRequestData("vnp_TransactionStatus", "00");
        parameters.AddRequestData("vnp_TransactionNo", transactionNo);
        return parameters.CreateRequestUrl("/api/v1/payments/vnpay/ipn", options.HashSecret);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task WalletPaymentActivation_SendsOneStudentAndOneTutorNotification_AndRecordsPendingEscrowLedger()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var studentWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = studentProfile.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var seedCredit = studentWallet.CreditAvailable(
            1_000_000m,
            DateTime.UtcNow,
            new WalletLedgerEntry(WalletTransactionType.TopUpCredit, "Seed", studentWallet.Id, "Initial seed"));
        Db.Wallets.Add(studentWallet);
        Db.WalletTransactions.Add(seedCredit);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(booking.Id));

        var enrollment = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.BookingId == booking.Id);
        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        tutorWallet.PendingBalance.Should().Be(900_000m);

        // 1. PendingBalance ledger entry recorded on activation (FR-SWALLET-005).
        var escrowCredit = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.WalletId == tutorWallet.Id && wt.Type == WalletTransactionType.EscrowHoldCredit);
        escrowCredit.Direction.Should().Be(FinancialDirection.Credit);
        escrowCredit.BalanceBucket.Should().Be(WalletBalanceBucket.Pending);
        escrowCredit.BalanceBefore.Should().Be(0m);
        escrowCredit.BalanceAfter.Should().Be(900_000m);
        escrowCredit.Amount.Should().Be(900_000m);
        escrowCredit.ReferenceId.Should().Be(enrollment.Id);

        // 2. Outbox emits PaymentSucceeded + EnrollmentActivated, NOT StudentWalletPaymentSucceeded.
        var outboxEvents = await Db.OutboxMessages.AsNoTracking()
            .Where(m => m.AggregateId == booking.Id || m.AggregateId == enrollment.Id)
            .ToListAsync();
        outboxEvents.Should().ContainSingle(m => m.EventType == BusinessEventTypes.PaymentSucceeded);
        outboxEvents.Should().ContainSingle(m => m.EventType == BusinessEventTypes.EnrollmentActivated);
        outboxEvents.Should().NotContain(m => m.EventType == BusinessEventTypes.StudentWalletPaymentSucceeded);

        // 3. Dispatch both activation events -> Student gets 1 notification + 1 email, Tutor gets 1 notification + 1 email.
        var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var paymentEvt = JsonSerializer.Deserialize<PaymentSucceededEvent>(
            outboxEvents.Single(m => m.EventType == BusinessEventTypes.PaymentSucceeded).Payload, jsonOpts)!;
        var activatedEvt = JsonSerializer.Deserialize<EnrollmentActivatedEvent>(
            outboxEvents.Single(m => m.EventType == BusinessEventTypes.EnrollmentActivated).Payload, jsonOpts)!;

        var writer = new TutorHub.Application.Features.Notifications.NotificationWriter(
            Db,
            StubIntegrationClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new TutorHub.Application.Options.EmailOptions { SiteUrl = "http://localhost:5173" }),
            NullLogger<TutorHub.Application.Features.Notifications.NotificationWriter>.Instance);
        var notifHandler = new EnrollmentNotificationHandler(writer);
        await notifHandler.Handle(paymentEvt, CancellationToken.None);
        await notifHandler.Handle(activatedEvt, CancellationToken.None);

        (await Db.Notifications.AsNoTracking().Where(n => n.UserId == studentUser.Id).ToListAsync())
            .Should().ContainSingle(n => n.Type == BusinessEventTypes.PaymentSucceeded);
        (await Db.EmailDeliveries.AsNoTracking().Where(e => e.UserId == studentUser.Id).ToListAsync())
            .Should().ContainSingle();
        (await Db.Notifications.AsNoTracking().Where(n => n.UserId == tutorUser.Id).ToListAsync())
            .Should().ContainSingle(n => n.Type == BusinessEventTypes.EnrollmentActivated);
        (await Db.EmailDeliveries.AsNoTracking().Where(e => e.UserId == tutorUser.Id).ToListAsync())
            .Should().ContainSingle();

        // 4. Cancelling enrollment records EscrowReleaseDebit on PendingBalance maintaining exact continuity (900k -> 0).
        await SendAsync(new CancelEnrollmentCommand(enrollment.Id, "Changed schedule"));

        var escrowDebit = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.WalletId == tutorWallet.Id && wt.Type == WalletTransactionType.EscrowReleaseDebit);
        escrowDebit.Direction.Should().Be(FinancialDirection.Debit);
        escrowDebit.BalanceBucket.Should().Be(WalletBalanceBucket.Pending);
        escrowDebit.BalanceBefore.Should().Be(900_000m);
        escrowDebit.BalanceAfter.Should().Be(0m);
        escrowDebit.Amount.Should().Be(900_000m);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWallet.Id)).PendingBalance.Should().Be(0m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task VnPayIpn_WhenTutorWalletMissing_RollsBackCleanly_AndSucceedsOnRetryAfterWalletProvisioned()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // Simulate corrupted/missing tutor wallet prior to IPN arrival.
        await Db.Wallets.Where(w => w.UserId == tutorUser.Id).ExecuteDeleteAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var payment = await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));

        using var client = Factory.CreateClient();
        var ipnUrl = SignedIpnUrl(payment.MerchantReference, amount: 900_000m, transactionNo: "540999");

        // 1. First IPN fails loudly (500) -> rolls back completely (Booking still Holding, Transaction still Pending).
        using var failedResponse = await client.GetAsync(ipnUrl);
        failedResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Holding);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id)).Should().BeFalse();
        (await Db.Transactions.AsNoTracking().SingleAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.BookingPayment))
            .Status.Should().Be(TransactionStatus.Pending);

        // 2. Operator repairs missing tutor wallet -> VNPay IPN retry succeeds cleanly!
        Db.ChangeTracker.Clear();
        Db.Wallets.Add(new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            TutorProfileId = tutor.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await Db.SaveChangesAsync();

        using var retryResponse = await client.GetAsync(ipnUrl);
        retryResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var ack = await retryResponse.Content.ReadFromJsonAsync<JsonElement>();
        ack.GetProperty("RspCode").GetString().Should().Be("00");

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Paid);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id)).Should().BeTrue();
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id)).PendingBalance.Should().Be(900_000m);
    }

    [Fact]
    public async Task ServiceLifecycle_CreateUpdateAndPublish_RejectZeroPerSessionPrice()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, existingService) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        // 1. CreateService rejects Price < TotalSessions (e.g. 2 VND / 5 sessions -> floor = 0).
        var createAct = () => SendAsync(new CreateServiceCommand(
            SubjectId: existingService.SubjectId,
            Title: "Invalid Price Service",
            Description: "Price too low for session count",
            ShortDescription: null,
            Tags: null,
            LearningScope: null,
            ExpectedOutcome: null,
            TotalSessions: 5,
            SessionDurationMinutes: 60,
            Price: 2m,
            TrialLessonUrl: null,
            TrialVideoUrl: null,
            CoverImageUrl: null));
        await createAct.Should().ThrowAsync<AppValidationException>();

        // 2. Create valid draft service (10 VND / 5 sessions = 2 VND/session), then UpdateService rejects raising TotalSessions to 20.
        var created = await SendAsync(new CreateServiceCommand(
            SubjectId: existingService.SubjectId,
            Title: "Valid Draft Service",
            Description: "Valid initial pricing",
            ShortDescription: null,
            Tags: null,
            LearningScope: null,
            ExpectedOutcome: null,
            TotalSessions: 5,
            SessionDurationMinutes: 60,
            Price: 10m,
            TrialLessonUrl: null,
            TrialVideoUrl: null,
            CoverImageUrl: null));

        var updateAct = () => SendAsync(new UpdateServiceCommand(
            ServiceId: created.Id,
            Title: null,
            Description: null,
            ShortDescription: null,
            Tags: null,
            LearningScope: null,
            ExpectedOutcome: null,
            TotalSessions: 20,
            SessionDurationMinutes: null,
            Price: null,
            TrialLessonUrl: null,
            TrialVideoUrl: null,
            CoverImageUrl: null));
        await updateAct.Should().ThrowAsync<BadRequestException>();

        // 3. PublishService rejects a pre-existing legacy row with Price < TotalSessions.
        await Db.Services.Where(s => s.Id == created.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 2m));

        var publishAct = () => SendAsync(new PublishServiceCommand(created.Id));
        await publishAct.Should().ThrowAsync<BadRequestException>();
    }
}
