using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using TutorHub.Api.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Services.CreateService;
using TutorHub.Application.Features.Services.PublishService;
using TutorHub.Application.Features.Services.UpdateService;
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
