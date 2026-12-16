using TutorHub.Application.Features.Enrollments.GetEnrollmentById;
using TutorHub.Application.Features.Enrollments.GetMyEnrollments;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Payments.VnPay;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Lesson 5.3 concurrent settlement integration tests against real PostgreSQL:
/// - Wallet vs VNPay concurrent payment race
/// - Two concurrent VNPay attempts on the same booking
/// - Concurrent duplicate IPN on a legacy Failed payment attempt
/// - Concurrent wallet payment + enrollment refund for the same Student + Tutor pair (deadlock guard)
/// - TopUp webhook idempotency matrix (repeated failure, gateway recovery, admin rejection)
/// - Full LateIpnRefund lifecycle preserving linkage after Admin settlement (RefundPending -> Refunded)
/// </summary>
public class ConcurrentSettlementTests : IntegrationTestBase
{
    public ConcurrentSettlementTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private string SignedCallbackUrl(
        string path,
        string reference,
        decimal amount = 900_000m,
        string responseCode = "00",
        string transactionNo = "987654321")
    {
        var options = Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value;
        var parameters = new VnPayLibrary();
        parameters.AddRequestData("vnp_TmnCode", options.TmnCode);
        parameters.AddRequestData("vnp_CurrCode", "VND");
        parameters.AddRequestData("vnp_TxnRef", reference);
        parameters.AddRequestData("vnp_Amount", VnPayLibrary.FormatMinorUnits(amount));
        parameters.AddRequestData("vnp_ResponseCode", responseCode);
        parameters.AddRequestData("vnp_TransactionStatus", responseCode == "00" ? "00" : "02");
        parameters.AddRequestData("vnp_TransactionNo", transactionNo);
        return parameters.CreateRequestUrl(path, options.HashSecret);
    }

    private static async Task<JsonElement> CallIpnAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> CallReturnAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data");
    }

    private async Task<Wallet> SeedFundedStudentWalletAsync(Guid studentUserId, Guid studentProfileId, decimal balance)
    {
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUserId,
            StudentProfileId = studentProfileId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var credit = wallet.CreditAvailable(
            balance,
            DateTime.UtcNow,
            new WalletLedgerEntry(WalletTransactionType.TopUpCredit, "Seed", wallet.Id, "Initial test balance"));
        Db.Wallets.Add(wallet);
        Db.WalletTransactions.Add(credit);
        await Db.SaveChangesAsync();
        return wallet;
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentWalletPayment_And_VnPayIpn_ActivatesOnce_AndPreservesFinancialInvariants()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 1_000_000m);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var vnPay = await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));

        using var client = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", vnPay.MerchantReference, amount: 900_000m, transactionNo: "111222333");

        var walletWon = false;
        var walletTask = Task.Run(async () =>
        {
            try
            {
                await SendAsync(new PayBookingFromWalletCommand(booking.Id));
                walletWon = true;
            }
            catch (ConflictException)
            {
                walletWon = false;
            }
        });
        var ipnTask = CallIpnAsync(client, ipnUrl);

        await Task.WhenAll(walletTask, ipnTask);
        var ipnAck = await ipnTask;
        ipnAck.GetProperty("RspCode").GetString().Should().Be("00");

        // Invariant 1: Exactly one Enrollment & Tutor PendingBalance funded once.
        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Paid);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(900_000m);

        var freshStudentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();

        if (walletWon)
        {
            // Wallet paid first, VNPay captured second -> duplicate-payment refund created!
            freshStudentWallet.AvailableBalance.Should().Be(100_000m);
            refunds.Should().ContainSingle();
            refunds[0].Amount.Should().Be(900_000m);
            refunds[0].SettlementRequired.Should().BeTrue();
            refunds[0].Description.Should().Contain("Duplicate payment for an already-paid booking");
        }
        else
        {
            // VNPay won first -> Wallet got 409 Conflict with zero debit and zero refund needed.
            freshStudentWallet.AvailableBalance.Should().Be(1_000_000m);
            refunds.Should().BeEmpty();
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task TwoConcurrentVnPayAttempts_OnSameBooking_ActivatesOnce_AndFlagsSecondForRefund()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var attempt1 = await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));
        var attempt2 = await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));

        using var client1 = Factory.CreateClient();
        using var client2 = Factory.CreateClient();
        var ipn1 = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", attempt1.MerchantReference, amount: 900_000m, transactionNo: "100001");
        var ipn2 = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", attempt2.MerchantReference, amount: 900_000m, transactionNo: "100002");

        var acks = await Task.WhenAll(CallIpnAsync(client1, ipn1), CallIpnAsync(client2, ipn2));
        acks.Select(a => a.GetProperty("RspCode").GetString()).Should().OnlyContain(c => c == "00");

        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(900_000m);

        var heldPayments = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Type == TransactionType.BookingPayment && t.Status == TransactionStatus.Held)
            .ToListAsync();
        heldPayments.Should().HaveCount(2);

        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        refunds.Should().ContainSingle();
        refunds[0].Amount.Should().Be(900_000m);
        refunds[0].SettlementRequired.Should().BeTrue();
        refunds[0].Description.Should().Be("Duplicate payment for an already-paid booking; refund required.");
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task DuplicateConcurrentIpn_OnLegacyFailedAttempt_CapturesOnce_WithoutSpuriousRefund()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var legacyRef = $"THBLEGACY{Guid.NewGuid():N}"[..24];
        Db.Transactions.Add(new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Amount = 900_000m,
            Type = TransactionType.BookingPayment,
            Status = TransactionStatus.Failed,
            PaymentGatewayRef = legacyRef,
            CreatedAt = DateTime.UtcNow.AddMinutes(-20)
        });
        await Db.SaveChangesAsync();

        using var client1 = Factory.CreateClient();
        using var client2 = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", legacyRef, amount: 900_000m, transactionNo: "555666777");

        var acks = await Task.WhenAll(CallIpnAsync(client1, ipnUrl), CallIpnAsync(client2, ipnUrl));
        acks.Select(a => a.GetProperty("RspCode").GetString()).Should().BeEquivalentTo(["00", "02"]);

        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking.Id)).Should().Be(1);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(900_000m);

        var heldPayments = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking.Id && t.Type == TransactionType.BookingPayment && t.Status == TransactionStatus.Held)
            .ToListAsync();
        heldPayments.Should().ContainSingle();
        heldPayments[0].PaymentGatewayRef.Should().Be($"{legacyRef}|555666777");

        // Must NOT create a spurious LateIpnRefund for the duplicate delivery of the same capture.
        (await Db.Transactions.AsNoTracking()
            .CountAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund))
            .Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentPayFromWallet_And_CancelEnrollmentRefund_SameStudentAndTutor_NeverDeadlocks()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 1_800_000m);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Booking 1: paid from wallet -> Student Available = 900k, Tutor Pending = 900k.
        var booking1 = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(booking1.Id));
        var enrollment1 = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.BookingId == booking1.Id);

        // Booking 2: Holding for the exact same Student + Tutor pair.
        var booking2 = await SendAsync(new CreateBookingCommand(service.Id));

        // Run opposite-direction wallet mutations concurrently (PayBookingFromWallet vs CancelEnrollment):
        // Deterministic WalletLockHelper (ORDER BY Id FOR UPDATE) guarantees zero PostgreSQL 40P01 deadlocks.
        var payTask = SendAsync(new PayBookingFromWalletCommand(booking2.Id));
        var cancelTask = SendAsync(new CancelEnrollmentCommand(enrollment1.Id, "Schedule conflict"));

        await Task.WhenAll(payTask, cancelTask);

        // Financial conservation:
        // Student started 1,800k - 900k (B1) - 900k (B2) + 900k (E1 refund) = 900k.
        // Tutor started 0 + 900k (B1) - 900k (E1 cancel) + 900k (B2) = 900k.
        var freshStudentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
        var freshTutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);

        freshStudentWallet.AvailableBalance.Should().Be(900_000m);
        freshTutorWallet.PendingBalance.Should().Be(900_000m);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollment1.Id)).Status.Should().Be(EnrollmentStatus.Cancelled);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.BookingId == booking2.Id)).Status.Should().Be(EnrollmentStatus.Active);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task TopUpWebhook_HandlesRepeatedFailure_GatewayRecovery_AndAdminRejectionSafely()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Case A & B: Gateway top-up -> Repeated Failed callbacks -> Late Success -> Duplicate Success.
        var gatewayTopUp = await SendAsync(new CreateVnPayTopUpCommand(250_000m, "127.0.0.1"));
        using var client = Factory.CreateClient();

        var failUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", gatewayTopUp.MerchantReference, amount: 250_000m, responseCode: "24", transactionNo: "400001");
        (await CallIpnAsync(client, failUrl)).GetProperty("RspCode").GetString().Should().Be("00");
        // Second repeated Failed callback must succeed idempotently without throwing.
        (await CallIpnAsync(client, failUrl)).GetProperty("RspCode").GetString().Should().Be("00");

        var walletAfterFails = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        walletAfterFails.AvailableBalance.Should().Be(0m);
        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.TransferReference == gatewayTopUp.MerchantReference))
            .Status.Should().Be(TopUpRequestStatus.Rejected);

        // Late gateway Success after gateway rejection recovers & credits once.
        var successUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", gatewayTopUp.MerchantReference, amount: 250_000m, responseCode: "00", transactionNo: "400002");
        (await CallIpnAsync(client, successUrl)).GetProperty("RspCode").GetString().Should().Be("00");
        // Duplicate Success returns "02" (Order already confirmed).
        (await CallIpnAsync(client, successUrl)).GetProperty("RspCode").GetString().Should().Be("02");

        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id)).AvailableBalance.Should().Be(250_000m);

        // Case C: Admin-rejected top-up receives late gateway Success -> MUST NOT auto-credit wallet; logs reconciliation audit.
        var adminRejectedRef = $"TOPUPADM{Guid.NewGuid():N}"[..24];
        var adminRejectedTopUp = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            WalletId = walletAfterFails.Id,
            Amount = 300_000m,
            TransferReference = adminRejectedRef,
            RequestedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        adminRejectedTopUp.Reject(admin.Id, "Suspected fraud review", DateTime.UtcNow.AddMinutes(-5));
        Db.TopUpRequests.Add(adminRejectedTopUp);
        await Db.SaveChangesAsync();

        var lateAfterAdminRejectUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", adminRejectedRef, amount: 300_000m, responseCode: "00", transactionNo: "400003");
        (await CallIpnAsync(client, lateAfterAdminRejectUrl)).GetProperty("RspCode").GetString().Should().Be("00");

        // Balance unchanged (still 250k), status still Rejected, audit logged.
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id)).AvailableBalance.Should().Be(250_000m);
        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.Id == adminRejectedTopUp.Id)).Status.Should().Be(TopUpRequestStatus.Rejected);
        (await Db.AuditLogs.AsNoTracking().AnyAsync(a =>
            a.Action == "TopUpGatewaySuccessAfterAdminReject" && a.EntityId == adminRejectedTopUp.Id.ToString()))
            .Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task LegacyExternalReference_ExcludesOnlyTheAuditedExcessRefund()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        await SeedFundedStudentWalletAsync(student.Id, profile.Id, 1_000_000m);
        SetCurrentUser(student.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new PayBookingFromWalletCommand(booking.Id));

        // Earlier bank settlement replaced LateIpnRefund-* with the provider's reference.
        var now = DateTime.UtcNow;
        var excess = Transaction.CreateRefund(booking.Id, null, null, null, 900_000m,
            $"BANK-{Guid.NewGuid():N}", null, now);
        excess.Status = TransactionStatus.Succeeded;
        excess.RefundedAt = now;
        Db.Transactions.Add(excess);
        Db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(), Action = "LateIpnRefundRequired", EntityName = "Transaction",
            EntityId = excess.Id.ToString(), CorrelationId = Guid.NewGuid().ToString()
        });
        await Db.SaveChangesAsync();

        var summary = (await SendAsync(new GetMyEnrollmentsQuery())).Items.Single(e => e.BookingId == booking.Id);
        Assert.Equal(0m, summary.RefundedAmount);
        Assert.Equal(0m, (await SendAsync(new GetEnrollmentByIdQuery(summary.Id))).RefundedAmount);
        await SendAsync(new CancelEnrollmentCommand(summary.Id, "Changed study plans"));
        Assert.Equal(900_000m, (await SendAsync(new GetEnrollmentByIdQuery(summary.Id))).RefundedAmount);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task LateIpnRefund_FullLifecycle_PreservesLinkageAfterAdminSettlement_AndUpdatesReturnStatusToRefunded()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 1_000_000m);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var vnPay = await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));

        // 1. Student pays via Wallet first -> Booking Paid + Enrollment Active.
        await SendAsync(new PayBookingFromWalletCommand(booking.Id));

        // 2. Late VNPay IPN arrives for the same Booking -> creates LateIpnRefund (SettlementRequired = true).
        using var client = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", vnPay.MerchantReference, amount: 900_000m, transactionNo: "888001");
        var returnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/return", vnPay.MerchantReference, amount: 900_000m, transactionNo: "888001");

        (await CallIpnAsync(client, ipnUrl)).GetProperty("RspCode").GetString().Should().Be("00");

        var vnPayTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == booking.Id && t.PaymentGatewayRef == $"{vnPay.MerchantReference}|888001");
        var expectedLinkageRef = $"LateIpnRefund-{vnPayTx.Id:N}";
        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund);
        refundTx.PaymentGatewayRef.Should().Be(expectedLinkageRef);
        refundTx.SettlementRequired.Should().BeTrue();
        refundTx.Description.Should().Be("Duplicate payment for an already-paid booking; refund required.");

        // 3. Return URL reports RefundPending (NOT Completed!).
        var beforeSettlement = await CallReturnAsync(client, returnUrl);
        beforeSettlement.GetProperty("success").GetBoolean().Should().BeFalse();
        beforeSettlement.GetProperty("status").GetString().Should().Be("RefundPending");

        // 4. Admin settles the refund with external bank reference -> PaymentGatewayRef linkage preserved, ExternalSettlementRef stored.
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new AdminProcessRefundCallbackCommand(
            RefundTransactionId: refundTx.Id,
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "BANK-REFUND-20261215",
            FailureReason: null));

        var settledRefund = await Db.Transactions.AsNoTracking().SingleAsync(t => t.Id == refundTx.Id);
        settledRefund.Status.Should().Be(TransactionStatus.Succeeded);
        settledRefund.SettlementRequired.Should().BeFalse();
        settledRefund.PaymentGatewayRef.Should().Be(expectedLinkageRef);
        settledRefund.ExternalSettlementRef.Should().Be("BANK-REFUND-20261215");

        // 5. Return URL now accurately reports Refunded (NEVER flips back to Completed!).
        var afterSettlement = await CallReturnAsync(client, returnUrl);
        afterSettlement.GetProperty("success").GetBoolean().Should().BeFalse();
        afterSettlement.GetProperty("status").GetString().Should().Be("Refunded");
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var summary = (await SendAsync(new GetMyEnrollmentsQuery())).Items.Single(e => e.BookingId == booking.Id);
        var detail = await SendAsync(new GetEnrollmentByIdQuery(summary.Id));
        Assert.Equal((0m, 0m), (summary.ReleasedAmount, summary.RefundedAmount));
        Assert.Equal((0m, 0m), (detail.ReleasedAmount, detail.RefundedAmount));
        Assert.Equal(900_000m, detail.TotalPrice - detail.ReleasedAmount - detail.RefundedAmount);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task LateIpn_OnAdminCancelledBooking_FlagsRefund_WhileSystemExpiredBooking_Revives()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        using var client = Factory.CreateClient();

        // A. Admin-cancelled booking -> late IPN MUST NOT revive; creates LateIpnRefund.
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var adminCancelledBooking = await SendAsync(new CreateBookingCommand(service.Id));
        var adminCancelledPay = await SendAsync(new InitiatePaymentCommand(adminCancelledBooking.Id, "127.0.0.1"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new CancelBookingCommand(adminCancelledBooking.Id, "Admin compliance cancellation"));

        var cancelledIpn = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", adminCancelledPay.MerchantReference, amount: 900_000m, transactionNo: "900101");
        (await CallIpnAsync(client, cancelledIpn)).GetProperty("RspCode").GetString().Should().Be("00");

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == adminCancelledBooking.Id)).Status.Should().Be(BookingStatus.Cancelled);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == adminCancelledBooking.Id)).Should().BeFalse();
        var cancelledRefund = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == adminCancelledBooking.Id && t.Type == TransactionType.StudentRefund);
        cancelledRefund.SettlementRequired.Should().BeTrue();
        cancelledRefund.Description.Should().Be("Late payment for a cancelled booking; refund required.");

        // B. System-expired booking -> late IPN revives Booking & activates Enrollment.
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var expiredBooking = await SendAsync(new CreateBookingCommand(service.Id));
        var expiredPay = await SendAsync(new InitiatePaymentCommand(expiredBooking.Id, "127.0.0.1"));

        var trackedExpired = await Db.Bookings.SingleAsync(b => b.Id == expiredBooking.Id);
        trackedExpired.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-5);
        await Db.SaveChangesAsync();
        await SendAsync(new ProcessBookingTimeoutsCommand());

        var expiredIpn = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", expiredPay.MerchantReference, amount: 900_000m, transactionNo: "900102");
        (await CallIpnAsync(client, expiredIpn)).GetProperty("RspCode").GetString().Should().Be("00");

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == expiredBooking.Id)).Status.Should().Be(BookingStatus.Paid);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == expiredBooking.Id)).Should().BeTrue();
    }
}
