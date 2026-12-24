using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog;
using TutorHub.Api.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.AdminCancelEnrollment;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.DTOs;
using TutorHub.Application.Features.Enrollments.GetEnrollmentById;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Services.CreateService;
using TutorHub.Application.Features.Services.PublishService;
using TutorHub.Application.Features.Services.UpdateService;
using TutorHub.Application.Features.Sessions.CancelSession;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Persistence;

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

        (await Db.Notifications.AnyAsync(n => n.UserId == studentUser.Id &&
            n.Type == "StudentWalletPaymentSucceeded")).Should().BeFalse();
        (await Db.Notifications.AsNoTracking().Where(n => n.UserId == studentUser.Id).ToListAsync())
            .Should().ContainSingle(n => n.Type == NotificationTypes.PaymentSucceeded);
        Emails.Sent.Should().ContainSingle(e => e.ToEmail == studentUser.Email);
        (await Db.Notifications.AsNoTracking().Where(n => n.UserId == tutorUser.Id).ToListAsync())
            .Should().ContainSingle(n => n.Type == NotificationTypes.EnrollmentActivated);
        Emails.Sent.Should().ContainSingle(e => e.ToEmail == tutorUser.Email);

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

    [Fact]
    public async Task RollbackIntegrity_WhenLedgerWriteFails_WalletActivation_RevertsAllStateAndSendsNoOutboundNotifications()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var now = DateTime.UtcNow;

        var studentWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = studentProfile.Id,
            CreatedAt = now,
            UpdatedAt = now
        };
        studentWallet.CreditAvailable(1_000_000m, now);
        Db.Wallets.Add(studentWallet);
        await Db.SaveChangesAsync();

        var booking = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));
        var connString = Db.Database.GetConnectionString()!;
        var tutorWalletId = await Db.Wallets.AsNoTracking()
            .Where(w => w.UserId == tutorUser.Id)
            .Select(w => w.Id)
            .SingleAsync();

        int walletTxBefore, txBefore, notifBefore;
        await using (var baselineDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            walletTxBefore = await baselineDb.WalletTransactions.AsNoTracking()
                .CountAsync(wt => wt.WalletId == studentWallet.Id || wt.WalletId == tutorWalletId);
            txBefore = await baselineDb.Transactions.AsNoTracking()
                .CountAsync(t => t.BookingId == booking.Id);
            notifBefore = await baselineDb.Notifications.AsNoTracking()
                .CountAsync(n => n.UserId == studentUser.Id || n.UserId == tutorUser.Id);
        }

        var failingInterceptor = new FailOnLedgerInsertInterceptor();
        var emailRecorder = new RecordingEmailSender();
        var realtimeMock = new Mock<IRealtimeNotifier>(MockBehavior.Strict);

        var failingOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(failingInterceptor)
            .Options;

        await using (var failingDb = new AppDbContext(failingOpts))
        {
            var actor = new TestCurrentUserService();
            actor.Set(studentUser.Id, UserRole.Student);
            var notifications = new NotificationService(
                failingDb,
                emailRecorder,
                StubIntegrationClock.Instance,
                Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "http://localhost:5173" }),
                NullLogger<NotificationService>.Instance,
                realtimeMock.Object);
            var activationService = new EnrollmentActivationService(
                failingDb,
                Microsoft.Extensions.Options.Options.Create(new PlatformFeeOptions { Rate = 0.10m }));
            var handler = new PayBookingFromWalletCommandHandler(
                notifications,
                failingDb,
                StubIntegrationClock.Instance,
                actor,
                activationService,
                NullLogger<PayBookingFromWalletCommandHandler>.Instance,
                Factory.Services.GetRequiredService<ITransactionLock>());

            var act = () => handler.Handle(new PayBookingFromWalletCommand(booking.Id), CancellationToken.None);
            (await act.Should().ThrowAsync<DbUpdateException>())
                .WithInnerException<InvalidOperationException>()
                .WithMessage("*Simulated WalletTransactions insert failure*");
        }

        failingInterceptor.Triggered.Should().BeTrue();
        emailRecorder.Sent.Should().BeEmpty();
        realtimeMock.VerifyNoOtherCalls();

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyDb.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Holding);
        (await verifyDb.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == booking.Id)).Should().BeFalse();
        (await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id)).AvailableBalance.Should().Be(1_000_000m);
        (await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId)).PendingBalance.Should().Be(0m);
        (await verifyDb.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.WalletId == studentWallet.Id || wt.WalletId == tutorWalletId)).Should().Be(walletTxBefore);
        (await verifyDb.Transactions.AsNoTracking()
            .CountAsync(t => t.BookingId == booking.Id)).Should().Be(txBefore);
        (await verifyDb.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == studentUser.Id || n.UserId == tutorUser.Id)).Should().Be(notifBefore);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task VnPayAndWalletActivation_UnifiedTutorWalletOwnership_HandlesValidNullAndMismatchedLinksCleanly()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, otherTutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var connString = Db.Database.GetConnectionString()!;

        var studentWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = null, // Legacy student wallet with null StudentProfileId (also tests backfill on wallet payment)
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var seedCredit = studentWallet.CreditAvailable(
            3_000_000m,
            DateTime.UtcNow,
            new WalletLedgerEntry(WalletTransactionType.TopUpCredit, "Seed", studentWallet.Id, "Initial balance"));
        Db.Wallets.Add(studentWallet);
        Db.WalletTransactions.Add(seedCredit);
        await Db.SaveChangesAsync();

        var tutorWalletId = await Db.Wallets.AsNoTracking()
            .Where(w => w.UserId == tutorUser.Id)
            .Select(w => w.Id)
            .SingleAsync();

        // Corrupt tutor wallet's TutorProfileId so it points to a DIFFERENT TutorProfile while keeping tutorUser.Id.
        await Db.Wallets
            .Where(w => w.Id == tutorWalletId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.TutorProfileId, otherTutor.Id));
        Db.ChangeTracker.Clear();

        // 1A. VNPay IPN (self-locked path, lockedTutorWallet = null) MUST reject mismatched TutorProfileId,
        //     NEVER overwrite the link, roll back completely, emit safe reconciliation logs (BookingId,
        //     TransactionId, MerchantReference, ProviderTransactionId, ErrorCode, CorrelationId, NO secrets/PII),
        //     create NO automatic refund, and remain retryable after operator repair.
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var vnPayBooking = await SendAsync(new CreateBookingCommand(service.Id));
        var vnPayPayment = await SendAsync(new InitiatePaymentCommand(vnPayBooking.Id, "127.0.0.1"));
        var pendingTxId = await Db.Transactions.AsNoTracking()
            .Where(t => t.PaymentGatewayRef == vnPayPayment.MerchantReference)
            .Select(t => t.Id)
            .SingleAsync();
        using var client = Factory.CreateClient();
        var ipnUrl = SignedIpnUrl(vnPayPayment.MerchantReference, amount: service.Price, transactionNo: "550001");
        const string correlationId = "corr-vnpay-reconcile-01";

        using (var failedRequest = new HttpRequestMessage(HttpMethod.Get, ipnUrl))
        {
            failedRequest.Headers.Add(CorrelationIdMiddleware.CorrelationIdHeader, correlationId);
            using var failedIpn = await client.SendAsync(failedRequest);
            failedIpn.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            failedIpn.Headers.TryGetValues(CorrelationIdMiddleware.CorrelationIdHeader, out var headerValues).Should().BeTrue();
            headerValues!.Single().Should().Be(correlationId);

            var failedBody = await failedIpn.Content.ReadAsStringAsync();
            using var failedDoc = JsonDocument.Parse(failedBody);
            failedDoc.RootElement.GetProperty("traceId").GetString().Should().Be(correlationId);
            failedBody.Should().NotContain(Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value.HashSecret);
        }

        // Also invoke HandlePaymentWebhookCommandHandler directly with a captured Serilog + ConsoleLogFormatter sink
        // to prove post-rollback reconciliation logs preserve safe identifiers and redact secrets/PII.
        var logSink = new InMemorySerilogSink();
        using (var serilogLogger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .WriteTo.Sink(logSink)
            .CreateLogger())
        using (var loggerFactory = new SerilogLoggerFactory(serilogLogger))
        using (Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId))
        {
            var options = Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value;
            var lib = new VnPayLibrary();
            lib.AddRequestData("vnp_TmnCode", options.TmnCode);
            lib.AddRequestData("vnp_CurrCode", "VND");
            lib.AddRequestData("vnp_TxnRef", vnPayPayment.MerchantReference);
            lib.AddRequestData("vnp_Amount", VnPayLibrary.FormatMinorUnits(service.Price));
            lib.AddRequestData("vnp_ResponseCode", "00");
            lib.AddRequestData("vnp_TransactionStatus", "00");
            lib.AddRequestData("vnp_TransactionNo", "550001");
            var signedQuery = new Uri("http://localhost" + lib.CreateRequestUrl("/api/v1/payments/vnpay/ipn", options.HashSecret)).Query;
            var parsedParams = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(signedQuery)
                .ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            await using var logCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
            using var handlerScope = Factory.Services.CreateScope();
            var webhookHandler = new HandlePaymentWebhookCommandHandler(
                new RecordingEmailSender().CreateService(logCtx),
                logCtx,
                handlerScope.ServiceProvider.GetRequiredService<IClock>(),
                handlerScope.ServiceProvider.GetRequiredService<IPaymentGateway>(),
                new EnrollmentActivationService(logCtx, handlerScope.ServiceProvider.GetRequiredService<IOptions<PlatformFeeOptions>>()),
                handlerScope.ServiceProvider.GetRequiredService<IAuditLogService>(),
                loggerFactory.CreateLogger<HandlePaymentWebhookCommandHandler>());

            await FluentActions.Awaiting(() => webhookHandler.Handle(new HandlePaymentWebhookCommand(parsedParams), CancellationToken.None))
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*does not belong to TutorProfile*");

            var errorLog = logSink.Events.Should().ContainSingle(e => e.Level == LogEventLevel.Error).Subject;
            var formatter = new ConsoleLogFormatter(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), development: false);
            using var sw = new StringWriter();
            formatter.Format(errorLog, sw);
            var formattedLog = sw.ToString();

            formattedLog.Should().Contain("ManualReviewRequired");
            formattedLog.Should().Contain("TUTOR_WALLET_OWNERSHIP_MISMATCH");
            formattedLog.Should().Contain(vnPayBooking.Id.ToString());
            formattedLog.Should().Contain(pendingTxId.ToString());
            formattedLog.Should().Contain(vnPayPayment.MerchantReference);
            formattedLog.Should().Contain("550001");
            formattedLog.Should().Contain(correlationId);
            formattedLog.Should().NotContain(parsedParams["vnp_SecureHash"]);
            formattedLog.Should().NotContain(options.HashSecret);
            formattedLog.Should().NotContain(studentUser.Email);
            formattedLog.Should().NotContain(tutorUser.Email);
        }

        await using (var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            var freshTutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId);
            freshTutorWallet.TutorProfileId.Should().Be(otherTutor.Id, "VNPay path must never overwrite a mismatched TutorProfileId");
            freshTutorWallet.PendingBalance.Should().Be(0m);
            freshTutorWallet.AvailableBalance.Should().Be(1_000_000m);
            (await verifyDb.Bookings.AsNoTracking().SingleAsync(b => b.Id == vnPayBooking.Id)).Status.Should().Be(BookingStatus.Holding);
            (await verifyDb.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == vnPayBooking.Id)).Should().Be(0);
            (await verifyDb.Sessions.AsNoTracking().CountAsync(s => s.Enrollment.BookingId == vnPayBooking.Id)).Should().Be(0);
            (await verifyDb.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == tutorWalletId)).Should().Be(0);
            var bookingTxs = await verifyDb.Transactions.AsNoTracking().Where(t => t.BookingId == vnPayBooking.Id).ToListAsync();
            bookingTxs.Should().ContainSingle("failed activation must not auto-create any refund transaction");
            bookingTxs[0].Status.Should().Be(TransactionStatus.Pending);
            bookingTxs[0].PaymentGatewayRef.Should().Be(vnPayPayment.MerchantReference);
        }

        // 1B. PayBookingFromWallet (explicit lockedTutorWallet path) MUST also reject mismatched TutorProfileId
        //     and leave both student and tutor wallets, booking, enrollments, sessions, and ledger untouched.
        var walletPayAct = () => SendAsAsync(studentUser.Id, UserRole.Student, new PayBookingFromWalletCommand(vnPayBooking.Id));
        await walletPayAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to TutorProfile*");

        await using (var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            var freshStudentWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
            freshStudentWallet.AvailableBalance.Should().Be(3_000_000m);
            freshStudentWallet.StudentProfileId.Should().BeNull("failed transaction must roll back student wallet backfill too");
            var freshTutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId);
            freshTutorWallet.TutorProfileId.Should().Be(otherTutor.Id);
            freshTutorWallet.PendingBalance.Should().Be(0m);
            (await verifyDb.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == vnPayBooking.Id)).Should().Be(0);
            (await verifyDb.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == studentWallet.Id)).Should().Be(1);
            (await verifyDb.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == tutorWalletId)).Should().Be(0);
        }

        // 2. Operator clears corrupted TutorProfileId to null (legacy state) -> VNPay IPN retry succeeds,
        //    backfills TutorProfileId = tutor.Id, activates 1 enrollment, and credits escrow once.
        await Db.Wallets
            .Where(w => w.Id == tutorWalletId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.TutorProfileId, (Guid?)null));
        Db.ChangeTracker.Clear();

        using var retryIpn = await client.GetAsync(ipnUrl);
        retryIpn.StatusCode.Should().Be(HttpStatusCode.OK);
        var ack = await retryIpn.Content.ReadFromJsonAsync<JsonElement>();
        ack.GetProperty("RspCode").GetString().Should().Be("00");

        // Replaying the exact same IPN again must return VNPay duplicate code "02" with zero extra money/ledger/enrollment.
        using var duplicateIpn = await client.GetAsync(ipnUrl);
        duplicateIpn.StatusCode.Should().Be(HttpStatusCode.OK);
        var duplicateAck = await duplicateIpn.Content.ReadFromJsonAsync<JsonElement>();
        duplicateAck.GetProperty("RspCode").GetString().Should().Be("02");

        await using (var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            var freshTutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId);
            freshTutorWallet.TutorProfileId.Should().Be(tutor.Id);
            freshTutorWallet.PendingBalance.Should().Be(service.Price);
            (await verifyDb.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == vnPayBooking.Id)).Should().Be(1);
            (await verifyDb.Sessions.AsNoTracking().CountAsync(s => s.Enrollment.BookingId == vnPayBooking.Id)).Should().Be(service.TotalSessions);
            (await verifyDb.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == tutorWalletId)).Should().Be(1);
            (await verifyDb.Transactions.AsNoTracking().CountAsync(t => t.BookingId == vnPayBooking.Id && t.Type == TransactionType.StudentRefund)).Should().Be(0);
        }

        // 3. Valid TutorProfileId + legacy null StudentProfileId on PayBookingFromWallet -> succeeds and backfills StudentProfileId.
        var walletBooking = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));
        await SendAsAsync(studentUser.Id, UserRole.Student, new PayBookingFromWalletCommand(walletBooking.Id));

        await using (var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            var freshStudentWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
            freshStudentWallet.StudentProfileId.Should().Be(studentProfile.Id);
            freshStudentWallet.AvailableBalance.Should().Be(3_000_000m - service.Price);
            var freshTutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId);
            freshTutorWallet.PendingBalance.Should().Be(service.Price * 2);
            (await verifyDb.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == walletBooking.Id)).Should().Be(1);
        }

        // 4. Mismatched StudentProfileId on PayBookingFromWallet -> rejected without debit or link overwrite.
        var otherStudentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"other-student-{Guid.NewGuid():N}@test.local",
            PasswordHash = "hash",
            FullName = "Other Student",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var otherStudentProfile = new StudentProfile
        {
            Id = Guid.NewGuid(),
            UserId = otherStudentUser.Id,
            User = otherStudentUser
        };
        Db.Users.Add(otherStudentUser);
        Db.StudentProfiles.Add(otherStudentProfile);
        await Db.SaveChangesAsync();
        await Db.Wallets
            .Where(w => w.Id == studentWallet.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.StudentProfileId, otherStudentProfile.Id));
        Db.ChangeTracker.Clear();

        var badStudentLinkBooking = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));
        var badStudentPayAct = () => SendAsAsync(studentUser.Id, UserRole.Student, new PayBookingFromWalletCommand(badStudentLinkBooking.Id));
        await badStudentPayAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to StudentProfile*");

        await using (var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            var freshStudentWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
            freshStudentWallet.StudentProfileId.Should().Be(otherStudentProfile.Id);
            freshStudentWallet.AvailableBalance.Should().Be(3_000_000m - service.Price);
            (await verifyDb.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == badStudentLinkBooking.Id)).Should().Be(0);
            (await verifyDb.Bookings.AsNoTracking().SingleAsync(b => b.Id == badStudentLinkBooking.Id)).Status.Should().Be(BookingStatus.Holding);
        }
    }

    private sealed class FailOnLedgerInsertInterceptor : DbCommandInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"WalletTransactions\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new InvalidOperationException("Simulated WalletTransactions insert failure.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"WalletTransactions\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new InvalidOperationException("Simulated WalletTransactions insert failure.");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class InMemorySerilogSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}

/// <summary>
/// C2 regression: activation must credit the GROSS escrow amount and every
/// allocated session must release its net payout without exhausting escrow.
/// </summary>
public class EnrollmentActivationServiceTests : IntegrationTestBase
{
    public EnrollmentActivationServiceTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task ActivateAsync_HoldsGrossEscrow_AndAllSessionsRelease()
    {
        // Arrange: wallet available seeded 1,000,000; service price 900,000 / 3 sessions.
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .Include(b => b.Subject)
            .FirstAsync(b => b.Id == bookingDto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();

        // Act: activate (mirrors the corrected IPN path).
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        await Db.SaveChangesAsync();

        // Assert: GROSS escrow credited (900,000), not net (810,000).
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == tutor.Id);
        wallet.PendingBalance.Should().Be(900_000m);
        wallet.AvailableBalance.Should().Be(1_000_000m);

        var sessions = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();
        sessions.Should().HaveCount(3);
        sessions.Sum(s => s.SessionPrice).Should().Be(900_000m);

        // Act: schedule + complete every session -> all payouts release.
        foreach (var s in sessions)
        {
            var tracked = await Db.Sessions.Include(x => x.Enrollment).FirstAsync(x => x.Id == s.Id);
            tracked.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
            await Db.SaveChangesAsync();

            await SeedHelper.CompleteAndReleasePayoutAsync(Db, tracked);
        }

        // Assert: escrow fully drained; net credited (1,000,000 + 3 * 270,000).
        var finalWallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == tutor.Id);
        finalWallet.PendingBalance.Should().Be(0m);
        finalWallet.AvailableBalance.Should().Be(1_810_000m);

        var enrollmentFresh = await Db.Enrollments.AsNoTracking().FirstAsync(e => e.Id == enrollment.Id);
        enrollmentFresh.Status.Should().Be(EnrollmentStatus.Completed);
    }

    [Fact]
    public async Task ActivateAsync_OnPostgres_LinksLegacyTutorWalletMissingTutorProfileId_AndLocksWhenNullPassed()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // Clear TutorProfileId on tutor's wallet to simulate a legacy unified wallet row.
        await Db.Wallets
            .Where(w => w.UserId == tutorUser.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.TutorProfileId, (Guid?)null));
        Db.ChangeTracker.Clear();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .Include(b => b.Subject)
            .FirstAsync(b => b.Id == bookingDto.Id);

        await using var tx = await Db.Database.BeginTransactionAsync();
        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        await activation.ActivateAsync(booking, DateTime.UtcNow);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();

        var freshWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        freshWallet.TutorProfileId.Should().Be(tutor.Id);
        freshWallet.PendingBalance.Should().Be(service.Price);
    }
}

/// <summary>
/// H2 regression: an Enrollment must complete once every Session is resolved,
/// even when one Session was cancelled.
/// </summary>
public class EnrollmentCompletionLifecycleTests : IntegrationTestBase
{
    public EnrollmentCompletionLifecycleTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Guid StudentUserId, Guid TutorUserId, Guid EnrollmentId, List<Session> Sessions)> SetupAsync()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var dto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == dto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        var sessions = await Db.Sessions
            .Where(s => s.EnrollmentId == enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        return (studentUser.Id, tutorUser.Id, enrollment.Id, sessions);
    }

    private async Task CompleteSessionAsync(Guid studentUserId, Guid tutorUserId, Guid sessionId)
    {
        var tracked = await Db.Sessions.Include(s => s.Enrollment).FirstAsync(s => s.Id == sessionId);
        tracked.Schedule(DateTime.UtcNow.AddHours(-15), DateTime.UtcNow.AddHours(-14));
        tracked.TryStartGracePeriod(DateTime.UtcNow.AddHours(-13), TimeSpan.FromHours(12));
        tracked.AutoComplete(DateTime.UtcNow);
        tracked.Enrollment.RecordCompletedSession(tracked.Id);
        await Db.SaveChangesAsync();
    }

    [Fact]
    public async Task CancellingLastUnresolvedSession_AfterOthersCompleted_CompletesEnrollment()
    {
        var (studentUserId, tutorUserId, enrollmentId, sessions) = await SetupAsync();

        // Complete sessions 1 and 2.
        await CompleteSessionAsync(studentUserId, tutorUserId, sessions[0].Id);
        await CompleteSessionAsync(studentUserId, tutorUserId, sessions[1].Id);

        // Cancel the last unresolved session.
        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CancelSessionCommand(sessions[2].Id, "Cannot attend final session"));

        var enrollment = await Db.Enrollments.AsNoTracking().FirstAsync(e => e.Id == enrollmentId);
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().NotBeNull();
        enrollment.CompletedSessions.Should().Be(2);
    }

    [Fact]
    public async Task CancellingOneSession_LeavesEnrollmentActive_UntilRestResolved()
    {
        var (studentUserId, _, enrollmentId, sessions) = await SetupAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CancelSessionCommand(sessions[0].Id, "Skip first session"));

        var enrollment = await Db.Enrollments.AsNoTracking().FirstAsync(e => e.Id == enrollmentId);
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task CancellingSession_DebitsTutorPendingBalance_AndCreatesStudentRefundTransaction()
    {
        var (studentUserId, _, enrollmentId, sessions) = await SetupAsync();
        var sessionToCancel = sessions[0];
        var enrollment = await Db.Enrollments.Include(e => e.TutorProfile).FirstAsync(e => e.Id == enrollmentId);
        var initialWallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == enrollment.TutorProfileId);
        var initialPending = initialWallet.PendingBalance;

        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CancelSessionCommand(sessionToCancel.Id, "Illness emergency"));

        var updatedWallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == enrollment.TutorProfileId);
        updatedWallet.PendingBalance.Should().Be(initialPending - sessionToCancel.SessionPrice);

        var refundTx = await Db.Transactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.SessionId == sessionToCancel.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Should().NotBeNull();
        refundTx!.Amount.Should().Be(sessionToCancel.SessionPrice);
        refundTx.SettlementRequired.Should().BeFalse();
        refundTx.Status.Should().Be(TransactionStatus.Succeeded);
    }
}

public class EnrollmentDetailContractTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task OpenApi_DescribesDetailSeparatelyFromCancellation()
    {
        using var host = new ApiBootFactory();
        using var client = host.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var detail = schemas.GetProperty(typeof(EnrollmentDetailDto).ToString()).GetProperty("properties");
        Assert.True(detail.TryGetProperty("sessions", out _));
        Assert.True(detail.TryGetProperty("refundedAmount", out _));
        var mutation = schemas.GetProperty(typeof(EnrollmentDto).ToString()).GetProperty("properties");
        Assert.False(mutation.TryGetProperty("refundedAmount", out _));
    }

    [Fact]
    public async Task Detail_MatchesParticipantSummary_AfterPayoutAndPartialCancellation()
    {
        var (tutor, profile, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, profile, admin.Id);
        tutor.AvatarUrl = "https://example.test/avatar.png";
        SetCurrentUser(student.Id, student.Role);
        var created = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.Include(b => b.StudentProfile).Include(b => b.TutorProfile)
            .SingleAsync(b => b.Id == created.Id);
        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        void SignIn(User actor)
        {
            SetCurrentUser(actor.Id, actor.Role);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(actor));
        }

        const string list = "/api/v1/enrollments";
        var url = $"{list}/{enrollment.Id}";
        async Task<JsonElement> Detail() => (await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");

        SignIn(student);
        var before = await Detail();
        Assert.Equal(0m, before.GetProperty("releasedAmount").GetDecimal());
        Assert.Equal(0m, before.GetProperty("refundedAmount").GetDecimal());
        await AssertDetailQueryCount(enrollment.Id);
        var first = await Db.Sessions.SingleAsync(s => s.EnrollmentId == enrollment.Id && s.SessionNumber == 1);
        await SeedHelper.CompleteAndReleasePayoutAsync(Db, first);
        using var cancel = await client.PostAsJsonAsync($"{url}/cancel", new { reason = "Changed study schedule" });
        cancel.EnsureSuccessStatusCode();
        var mutation = (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        string[] added = ["studentName", "tutorName", "studentAvatarUrl", "tutorAvatarUrl", "releasedAmount", "refundedAmount"];
        foreach (var key in added) Assert.False(mutation.TryGetProperty(key, out _));

        foreach (var actor in new[] { student, tutor, admin })
        {
            SignIn(actor);
            var detail = await Detail();
            Assert.Equal(enrollment.Id, detail.GetProperty("id").GetGuid());
            Assert.Equal(3, detail.GetProperty("sessions").GetArrayLength());
            Assert.Equal(first.SessionPrice, detail.GetProperty("releasedAmount").GetDecimal());
            Assert.Equal(service.Price - first.SessionPrice, detail.GetProperty("refundedAmount").GetDecimal());
            Assert.False(detail.TryGetProperty("studentEmail", out _));
            Assert.False(detail.TryGetProperty("tutorEmail", out _));
            if (actor == admin) continue;
            var page = await client.GetFromJsonAsync<JsonElement>(list);
            var summary = page.GetProperty("data").GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == enrollment.Id);
            foreach (var key in added) Assert.True(JsonElement.DeepEquals(summary.GetProperty(key), detail.GetProperty(key)), key);
        }

        service.SoftDelete(admin.Id, DateTime.UtcNow);
        await Db.SaveChangesAsync();
        Assert.True((await Detail()).GetProperty("serviceArchived").GetBoolean());
        var (outsider, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SignIn(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{list}/{Guid.NewGuid()}")).StatusCode);
    }

    private async Task AssertDetailQueryCount(Guid id)
    {
        var commands = 0;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString)
            .LogTo(_ => commands++, [RelationalEventId.CommandExecuted]);
        await using var db = new AppDbContext(options.Options);
        var handler = new GetEnrollmentByIdQueryHandler(db, Factory.CurrentUser);
        await handler.Handle(new GetEnrollmentByIdQuery(id), CancellationToken.None);
        Assert.InRange(commands, 1, 2); // Contract with sessions, plus at most one aggregate.
    }
}

/// <summary>
/// Regression tests for enrollment cancellation refund lifecycle: refunds from
/// enrollment cancellation credit the Student Wallet immediately with a Succeeded
/// StudentRefund transaction (SettlementRequired = false).
/// </summary>
public class EnrollmentRefundLifecycleTests : IntegrationTestBase
{
    public EnrollmentRefundLifecycleTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Guid StudentUserId, Guid TutorUserId, Guid EnrollmentId)> SetupActiveEnrollmentAsync()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var dto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == dto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        return (studentUser.Id, tutorUser.Id, enrollment.Id);
    }

    [Fact]
    public async Task StudentCancel_CreditsStudentWalletImmediately_WithSucceededRefund()
    {
        var (studentUserId, _, enrollmentId) = await SetupActiveEnrollmentAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CancelEnrollmentCommand(enrollmentId, "Schedule conflict"));

        var refund = await Db.Transactions.AsNoTracking()
            .FirstAsync(t => t.BookingId == (Db.Enrollments.AsNoTracking()
                .First(e => e.Id == enrollmentId).BookingId)
                && t.Type == TransactionType.StudentRefund);

        refund.Status.Should().Be(TransactionStatus.Succeeded);
        refund.SettlementRequired.Should().BeFalse();
        refund.RefundedAt.Should().NotBeNull();
        refund.Amount.Should().Be(900_000m);
    }

    [Fact]
    public async Task TutorCannotContinue_CreditsStudentWalletImmediately_WithSucceededRefund()
    {
        var (_, tutorUserId, enrollmentId) = await SetupActiveEnrollmentAsync();

        SetCurrentUser(tutorUserId, UserRole.Tutor);
        await SendAsync(new TutorCannotContinueCommand(enrollmentId, "Tutor unavailable"));

        var bookingId = (await Db.Enrollments.AsNoTracking().FirstAsync(e => e.Id == enrollmentId)).BookingId;
        var refund = await Db.Transactions.AsNoTracking()
            .FirstAsync(t => t.BookingId == bookingId && t.Type == TransactionType.StudentRefund);

        refund.Status.Should().Be(TransactionStatus.Succeeded);
        refund.SettlementRequired.Should().BeFalse();
        refund.RefundedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task TutorCannotContinue_ConcurrentRequestsRefundOnlyOnce()
    {
        var (_, tutorUserId, enrollmentId) = await SetupActiveEnrollmentAsync();
        SetCurrentUser(tutorUserId, UserRole.Tutor);
        using var client = Factory.CreateClient();
        var tutorUser = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == tutorUserId);
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(tutorUser));
        var url = $"/api/v1/enrollments/{enrollmentId}/tutor-cannot-continue";
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync(url, new { reason = "Tutor cannot continue these lessons" }),
            client.PostAsJsonAsync(url, new { reason = "Tutor cannot continue these lessons" }));
        responses.Select(r => r.StatusCode).Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        var enrollment = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollmentId);
        enrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
        var refunds = await Db.Transactions.AsNoTracking().Where(t => t.BookingId == enrollment.BookingId && t.Type == TransactionType.StudentRefund).ToListAsync();
        refunds.Should().ContainSingle().Which.Amount.Should().Be(900_000m);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == enrollment.TutorProfileId)).PendingBalance.Should().Be(0m);
    }

    [Fact]
    public async Task AdminCancelApi_RefundsOnce_AndRejectsRepeat()
    {
        var (_, _, enrollmentId) = await SetupActiveEnrollmentAsync();
        var admin = await Db.Users.AsNoTracking().FirstAsync(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active);
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(admin));
        var url = $"/api/v1/admin/enrollments/{enrollmentId}/cancel";
        var payload = new { reason = "Administrative decision to stop this enrollment" };
        (await client.PostAsJsonAsync(url, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(url, payload)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var enrollment = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollmentId);
        enrollment.CancelledBy.Should().Be(CancelledBy.Admin);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == enrollment.BookingId && t.Type == TransactionType.StudentRefund)).Should().Be(1);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Tutor)]
    [InlineData(UserRole.Admin)]
    public async Task Cancel_WhenScheduledSessionAlreadyStarted_RejectsWithoutRefund(UserRole actor)
    {
        var (studentUserId, tutorUserId, enrollmentId) = await SetupActiveEnrollmentAsync();
        var now = DateTime.UtcNow;
        var startedSession = await Db.Sessions.FirstAsync(s => s.EnrollmentId == enrollmentId && s.SessionNumber == 1);
        startedSession.Schedule(now.AddHours(-2), now.AddHours(-1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var enrollmentBefore = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollmentId);
        var pendingBefore = await Db.Wallets.AsNoTracking()
            .Where(w => w.TutorProfileId == enrollmentBefore.TutorProfileId)
            .Select(w => w.PendingBalance)
            .SingleAsync();

        var actingUserId = actor switch
        {
            UserRole.Student => studentUserId,
            UserRole.Tutor => tutorUserId,
            UserRole.Admin => await Db.Users.AsNoTracking()
                .Where(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active)
                .Select(u => u.Id).FirstAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(actor))
        };
        SetCurrentUser(actingUserId, actor);

        IRequest<EnrollmentDto> command = actor switch
        {
            UserRole.Student => new CancelEnrollmentCommand(enrollmentId, "Cancel after session starts"),
            UserRole.Tutor => new TutorCannotContinueCommand(enrollmentId, "Cancel after session starts"),
            UserRole.Admin => new AdminCancelEnrollmentCommand(enrollmentId, "Cancel after session starts"),
            _ => throw new ArgumentOutOfRangeException(nameof(actor))
        };

        Func<Task> act = async () => await SendAsync(command);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that has already started.");

        var enrollmentAfter = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollmentId);
        enrollmentAfter.Status.Should().Be(EnrollmentStatus.Active);
        enrollmentAfter.CancelledAt.Should().BeNull();
        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == startedSession.Id)).Status
            .Should().Be(SessionStatus.Scheduled);
        (await Db.Wallets.AsNoTracking().Where(w => w.TutorProfileId == enrollmentBefore.TutorProfileId)
            .Select(w => w.PendingBalance).SingleAsync()).Should().Be(pendingBefore);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == enrollmentBefore.BookingId
            && t.Type == TransactionType.StudentRefund)).Should().Be(0);
    }
}
