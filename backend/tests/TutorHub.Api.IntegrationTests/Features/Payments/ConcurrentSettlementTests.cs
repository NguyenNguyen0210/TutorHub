using TutorHub.Application.Features.Enrollments.GetEnrollmentById;
using TutorHub.Application.Features.Enrollments.GetMyEnrollments;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Sessions.CancelSession;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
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

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task PayBookingFromWallet_DoesNotLockTutorWalletTwice_WhileVnPayStillLocksTutorWallet()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 2_000_000m);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var walletBooking = await SendAsync(new CreateBookingCommand(service.Id));

        // 1. Wallet payment path: SQL interceptor verifies Wallets FOR UPDATE runs ONLY ONCE (WalletLockHelper).
        var walletRecorder = new SqlCommandRecorder();
        var walletOptions = new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString)
            .AddInterceptors(walletRecorder)
            .Options;

        await using (var recordedDb = new TutorHub.Infrastructure.Persistence.AppDbContext(walletOptions))
        {
            var actor = new TestCurrentUserService();
            actor.Set(studentUser.Id, UserRole.Student);
            var activation = new TutorHub.Application.Features.Enrollments.Common.EnrollmentActivationService(
                recordedDb,
                Factory.Services.GetRequiredService<IOptions<TutorHub.Application.Options.PlatformFeeOptions>>());
            var handler = new PayBookingFromWalletCommandHandler(
                Emails.CreateService(recordedDb),
                recordedDb,
                StubIntegrationClock.Instance,
                actor,
                activation,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PayBookingFromWalletCommandHandler>.Instance,
                Factory.Services.GetRequiredService<TutorHub.Application.Abstractions.Concurrency.ITransactionLock>());

            var result = await handler.Handle(new PayBookingFromWalletCommand(walletBooking.Id), CancellationToken.None);
            result.BookingId.Should().Be(walletBooking.Id);
        }

        var walletLockSql = walletRecorder.Commands
            .Where(sql => sql.Contains("\"Wallets\"", StringComparison.Ordinal)
                && sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            .ToList();
        walletLockSql.Should().ContainSingle(
            "PayBookingFromWallet must lock student+tutor wallets once via WalletLockHelper and never lock the tutor wallet a second time in EnrollmentActivationService");

        var freshStudentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
        var freshTutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);
        freshStudentWallet.AvailableBalance.Should().Be(1_100_000m);
        freshTutorWallet.PendingBalance.Should().Be(900_000m);
        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == walletBooking.Id)).Should().Be(1);
        (await Db.Sessions.AsNoTracking().CountAsync(s => s.Enrollment.BookingId == walletBooking.Id)).Should().Be(3);

        // 2. VNPay webhook path: caller does NOT lock tutor wallet, so EnrollmentActivationService MUST still acquire FOR UPDATE on Wallets.
        var vnPayBooking = await SendAsync(new CreateBookingCommand(service.Id));
        var vnPayInit = await SendAsync(new InitiatePaymentCommand(vnPayBooking.Id, "127.0.0.1"));

        var vnPayRecorder = new SqlCommandRecorder();
        var vnPayOptions = new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString)
            .AddInterceptors(vnPayRecorder)
            .Options;

        await using (var recordedDb = new TutorHub.Infrastructure.Persistence.AppDbContext(vnPayOptions))
        {
            var activation = new TutorHub.Application.Features.Enrollments.Common.EnrollmentActivationService(
                recordedDb,
                Factory.Services.GetRequiredService<IOptions<TutorHub.Application.Options.PlatformFeeOptions>>());
            var audit = new TutorHub.Infrastructure.Auditing.AuditLogService(
                recordedDb,
                new Microsoft.AspNetCore.Http.HttpContextAccessor(),
                StubIntegrationClock.Instance);
            var handler = new TutorHub.Application.Features.Payments.HandlePaymentWebhook.HandlePaymentWebhookCommandHandler(
                Emails.CreateService(recordedDb),
                recordedDb,
                StubIntegrationClock.Instance,
                Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Payments.IPaymentGateway>(),
                activation,
                audit,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<TutorHub.Application.Features.Payments.HandlePaymentWebhook.HandlePaymentWebhookCommandHandler>.Instance);

            var options = Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value;
            var lib = new VnPayLibrary();
            var rawParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["vnp_TmnCode"] = options.TmnCode,
                ["vnp_CurrCode"] = "VND",
                ["vnp_TxnRef"] = vnPayInit.MerchantReference,
                ["vnp_Amount"] = VnPayLibrary.FormatMinorUnits(900_000m),
                ["vnp_ResponseCode"] = "00",
                ["vnp_TransactionStatus"] = "00",
                ["vnp_TransactionNo"] = "777888999"
            };
            foreach (var (k, v) in rawParams) lib.AddResponseData(k, v);
            rawParams["vnp_SecureHash"] = lib.CreateResponseSignature(options.HashSecret);

            var ack = await handler.Handle(
                new TutorHub.Application.Features.Payments.HandlePaymentWebhook.HandlePaymentWebhookCommand(rawParams),
                CancellationToken.None);
            ack.Code.Should().Be("00");
        }

        var vnPayWalletLocks = vnPayRecorder.Commands
            .Where(sql => sql.Contains("\"Wallets\"", StringComparison.Ordinal)
                && sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            .ToList();
        vnPayWalletLocks.Should().ContainSingle("VNPay activation path must still acquire FOR UPDATE on tutor wallet");
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(1_800_000m);
        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == vnPayBooking.Id)).Should().Be(1);
        (await Db.Sessions.AsNoTracking().CountAsync(s => s.Enrollment.BookingId == vnPayBooking.Id)).Should().Be(3);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_TwoWalletPayments_And_WalletVsVnPay_ConserveBalancesLedgerEnrollmentAndSessions()
    {
        // A. Barriered two concurrent wallet payments on the same booking.
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 2_000_000m);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking1 = await SendAsync(new CreateBookingCommand(service.Id));

        async Task<bool> TryPayWalletAsync(Guid bookingId)
        {
            try
            {
                await SendAsAsync(studentUser.Id, UserRole.Student, new PayBookingFromWalletCommand(bookingId));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        await using (var barrier = await Db.Database.BeginTransactionAsync())
        {
            await Db.Bookings
                .FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"Id\" = {booking1.Id} FOR UPDATE")
                .AsNoTracking()
                .FirstAsync();
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            var t1 = TryPayWalletAsync(booking1.Id);
            var t2 = TryPayWalletAsync(booking1.Id);
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), t1, t2);
            }
            finally
            {
                await barrier.CommitAsync();
            }

            var outcomes = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(15));
            outcomes.Count(ok => ok).Should().Be(1);
            outcomes.Count(ok => !ok).Should().Be(1);
        }

        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id)).AvailableBalance.Should().Be(1_100_000m);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(900_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.ReferenceId == booking1.Id && t.Type == WalletTransactionType.CoursePaymentDebit)).Should().Be(1);
        var enrollment1 = await Db.Enrollments.AsNoTracking().Include(e => e.Sessions).SingleAsync(e => e.BookingId == booking1.Id);
        enrollment1.Sessions.Should().HaveCount(3);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.ReferenceId == enrollment1.Id && t.Type == WalletTransactionType.EscrowHoldCredit)).Should().Be(1);

        // B. Barriered Wallet payment vs VNPay IPN on a second booking.
        var booking2 = await SendAsync(new CreateBookingCommand(service.Id));
        var vnPay = await SendAsync(new InitiatePaymentCommand(booking2.Id, "127.0.0.1"));
        using var client = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", vnPay.MerchantReference, amount: 900_000m, transactionNo: "222333444");

        bool walletWon;
        JsonElement ipnAck;
        await using (var barrier = await Db.Database.BeginTransactionAsync())
        {
            await Db.Bookings
                .FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"Id\" = {booking2.Id} FOR UPDATE")
                .AsNoTracking()
                .FirstAsync();
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            var payTask = TryPayWalletAsync(booking2.Id);
            var ipnTask = CallIpnAsync(client, ipnUrl);
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), payTask, ipnTask);
            }
            finally
            {
                await barrier.CommitAsync();
            }

            walletWon = await payTask.WaitAsync(TimeSpan.FromSeconds(15));
            ipnAck = await ipnTask.WaitAsync(TimeSpan.FromSeconds(15));
        }

        ipnAck.GetProperty("RspCode").GetString().Should().Be("00");
        var enrollment2 = await Db.Enrollments.AsNoTracking().Include(e => e.Sessions).SingleAsync(e => e.BookingId == booking2.Id);
        enrollment2.Sessions.Should().HaveCount(3);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id)).PendingBalance.Should().Be(1_800_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.ReferenceId == enrollment2.Id && t.Type == WalletTransactionType.EscrowHoldCredit)).Should().Be(1);

        var studentAfter = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == studentWallet.Id);
        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == booking2.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        if (walletWon)
        {
            studentAfter.AvailableBalance.Should().Be(200_000m);
            refunds.Should().ContainSingle(r => r.Amount == 900_000m && r.SettlementRequired);
        }
        else
        {
            studentAfter.AvailableBalance.Should().Be(1_100_000m);
            refunds.Should().BeEmpty();
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task WalletLockHelper_SameUserId_TwoUsers_AndReversedInputOrder_LocksDeterministicallyWithoutDeadlock()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, studentProfile, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentWallet = await SeedFundedStudentWalletAsync(studentUser.Id, studentProfile.Id, 500_000m);
        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var txLock = Factory.Services.GetRequiredService<ITransactionLock>();

        // 0. Guard: calling without active transaction throws InvalidOperationException.
        var noTxAct = () => WalletLockHelper.LockByUserIdsAsync(Db, txLock, tutorUser.Id, studentUser.Id, CancellationToken.None);
        await noTxAct.Should().ThrowAsync<InvalidOperationException>();

        // 1. Same UserId (tutor, tutor) via parameterized IN (...) returns single wallet and holds real FOR UPDATE lock.
        await using (var ctx1 = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options))
        await using (var tx1 = await ctx1.Database.BeginTransactionAsync())
        {
            var single = await WalletLockHelper.LockByUserIdsAsync(ctx1, txLock, tutorUser.Id, tutorUser.Id, CancellationToken.None);
            single.Should().ContainSingle(w => w.Id == tutorWallet.Id);
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(ctx1);
            var waiterPid = new BackendPidCaptureInterceptor();

            // Second independent connection locking the same user must block until tx1 commits.
            var waiterTask = Task.Run(async () =>
            {
                await using var ctx2 = new TutorHub.Infrastructure.Persistence.AppDbContext(
                    new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(waiterPid)
                        .Options);
                await using var tx2 = await ctx2.Database.BeginTransactionAsync();
                var locked = await WalletLockHelper.LockByUserIdsAsync(ctx2, txLock, tutorUser.Id, tutorUser.Id, CancellationToken.None);
                await tx2.CommitAsync();
                return locked.Select(w => w.Id).ToList();
            });

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, blockerPid, () => [waiterPid.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), waiterTask);
            }
            finally
            {
                await tx1.CommitAsync();
            }

            var waiterIds = await waiterTask.WaitAsync(TimeSpan.FromSeconds(10));
            waiterIds.Should().ContainSingle().Which.Should().Be(tutorWallet.Id);
        }

        // 2 & 3. Two distinct UserIds in normal AND reversed input order racing behind a barrier on the
        //        lower-Id wallet: both acquire in identical ORDER BY "Id" order with zero deadlock.
        var expectedOrderedIds = new[] { studentWallet.Id, tutorWallet.Id }.OrderBy(id => id).ToList();
        var lowerWalletId = expectedOrderedIds[0];

        await using (var barrierCtx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Wallets\" WHERE \"Id\" = {lowerWalletId} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);
            var forwardPid = new BackendPidCaptureInterceptor();
            var reversedPid = new BackendPidCaptureInterceptor();

            async Task<List<Guid>> LockPairAsync(Guid first, Guid second, BackendPidCaptureInterceptor pidCapture)
            {
                await using var ctx = new TutorHub.Infrastructure.Persistence.AppDbContext(
                    new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(pidCapture)
                        .Options);
                await using var tx = await ctx.Database.BeginTransactionAsync();
                var wallets = await WalletLockHelper.LockByUserIdsAsync(ctx, txLock, first, second, CancellationToken.None);
                await tx.CommitAsync();
                return wallets.Select(w => w.Id).ToList();
            }

            var forwardTask = Task.Run(() => LockPairAsync(studentUser.Id, tutorUser.Id, forwardPid));
            var reversedTask = Task.Run(() => LockPairAsync(tutorUser.Id, studentUser.Id, reversedPid));

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db,
                    barrierPid,
                    () => [forwardPid.CurrentPid, reversedPid.CurrentPid],
                    expectedWaiterCount: 2,
                    timeout: TimeSpan.FromSeconds(10),
                    forwardTask,
                    reversedTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

            var results = await Task.WhenAll(forwardTask, reversedTask).WaitAsync(TimeSpan.FromSeconds(15));
            results[0].Should().Equal(expectedOrderedIds);
            results[1].Should().Equal(expectedOrderedIds);
        }
    }

    private static Guid CreateControlledUuid(string prefix) =>
        Guid.Parse(prefix + Guid.NewGuid().ToString("N")[20..]);

    private async Task<(User TutorUser, TutorProfile Tutor, Wallet TutorWallet, User StudentUser, StudentProfile Student, Service Service, User Admin)>
        SeedControlledHighTutorWalletPairWithoutStudentWalletAsync()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // Update the seeded tutor wallet's PK to a controlled high UUID (T = ffffffff-...) so any student
        // wallet S (both controlled 00000001-... and production Guid.NewGuid()) sorts strictly S < T in PostgreSQL.
        var controlledTutorWalletId = CreateControlledUuid("ffffffff-ffff-4fff-bfff-");
        await Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Wallets\" SET \"Id\" = {controlledTutorWalletId} WHERE \"UserId\" = {tutorUser.Id}");
        Db.ChangeTracker.Clear();

        var controlledTutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == controlledTutorWalletId);
        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse();
        return (tutorUser, tutor, controlledTutorWallet, studentUser, student, service, admin);
    }

    private async Task<Enrollment> SeedPaidActiveEnrollmentDirectlyAsync(
        StudentProfile student,
        TutorProfile tutor,
        Service service,
        Wallet tutorWallet,
        decimal price)
    {
        var now = DateTime.UtcNow;
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = student.Id,
            TutorProfileId = tutor.Id,
            SubjectId = service.SubjectId,
            ServiceId = service.Id,
            TotalPrice = price,
            TotalSessions = 1,
            SessionDurationMinutes = 60,
            HoldingExpiresAt = now.AddMinutes(15),
            CreatedAt = now
        };
        booking.MarkPaid(now);

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            StudentProfileId = student.Id,
            TutorProfileId = tutor.Id,
            SubjectId = service.SubjectId,
            ServiceId = service.Id,
            TotalPrice = price,
            TotalSessions = 1,
            SessionDurationMinutes = 60,
            PlatformFeeRate = 0.10m,
            CreatedAt = now
        };
        enrollment.Activate();
        enrollment.Sessions.Add(new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            SessionNumber = 1,
            SessionPrice = price
        });

        Db.Bookings.Add(booking);
        Db.Enrollments.Add(enrollment);
        if (price > 0m)
        {
            var trackedTutorWallet = await Db.Wallets.SingleAsync(w => w.Id == tutorWallet.Id);
            var escrowCredit = trackedTutorWallet.CreditPending(
                price,
                now,
                new WalletLedgerEntry(WalletTransactionType.EscrowHoldCredit, "SeedBooking", booking.Id, "Seed escrow hold"));
            Db.WalletTransactions.Add(escrowCredit);
        }
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return enrollment;
    }

    private async Task<EnrollmentDto> CancelEnrollmentWithPidAsync(
        string connString,
        Guid enrollmentId,
        Guid studentUserId,
        BackendPidCaptureInterceptor pidCapture)
    {
        await using var ctx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(pidCapture)
                .Options);
        using var scope = Factory.Services.CreateScope();
        var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var currentUser = new TestCurrentUserService();
        currentUser.Set(studentUserId, UserRole.Student);

        var service = new EnrollmentCancellationService(
            new RecordingEmailSender().CreateService(ctx),
            ctx,
            clock,
            new AuditLogService(ctx, new HttpContextAccessor(), clock),
            currentUser,
            new StudentWalletService(ctx, txLock),
            new SessionSchedulePolicy(scope.ServiceProvider.GetRequiredService<IOptions<SchedulingOptions>>(), clock),
            txLock);

        return await service.CancelAsync(
            new EnrollmentCancellationRequest(enrollmentId, studentUserId, CancelledBy.Student, "Concurrent refund deadlock test"),
            CancellationToken.None);
    }

    private async Task<PayBookingFromWalletResultDto> PayBookingWithPidAsync(
        string connString,
        Guid bookingId,
        Guid studentUserId,
        BackendPidCaptureInterceptor pidCapture)
    {
        await using var ctx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(pidCapture)
                .Options);
        using var scope = Factory.Services.CreateScope();
        var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var currentUser = new TestCurrentUserService();
        currentUser.Set(studentUserId, UserRole.Student);

        var handler = new PayBookingFromWalletCommandHandler(
            new RecordingEmailSender().CreateService(ctx),
            ctx,
            clock,
            currentUser,
            new EnrollmentActivationService(ctx, scope.ServiceProvider.GetRequiredService<IOptions<PlatformFeeOptions>>()),
            NullLogger<PayBookingFromWalletCommandHandler>.Instance,
            txLock);

        return await handler.Handle(new PayBookingFromWalletCommand(bookingId), CancellationToken.None);
    }

    private async Task WaitForCompletedOrBlockedByAsync(
        int blockerPid,
        Task watchedTask,
        Func<int> getWatchedPid,
        TimeSpan timeout,
        params Task[] mustNotFaultTasks)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var t in mustNotFaultTasks)
            {
                if (t.IsFaulted)
                {
                    throw new InvalidOperationException("Sibling task faulted while setting up lock wait.", t.Exception!.GetBaseException());
                }
            }

            if (watchedTask.IsFaulted)
            {
                throw new InvalidOperationException("Watched task faulted unexpectedly.", watchedTask.Exception!.GetBaseException());
            }

            if (watchedTask.IsCompletedSuccessfully)
            {
                return;
            }

            var pid = getWatchedPid();
            if (pid > 0 && pid != blockerPid)
            {
                var blocked = await PostgresLockWaitHelper.GetBlockedPidsByBlockerAsync(Db, blockerPid);
                if (blocked.Contains(pid))
                {
                    return;
                }
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for watched task to either commit or block transitively on PID {blockerPid}.");
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentRefunds_WhenStudentWalletInitiallyMissingAndSLessThanT_NeverDeadlocks()
    {
        var (tutorUser, tutor, tutorWallet, studentUser, student, service, _) =
            await SeedControlledHighTutorWalletPairWithoutStudentWalletAsync();

        var enrollment1 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 900_000m);
        var enrollment2 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 900_000m);

        var connString = Db.Database.GetConnectionString()!;
        var controlledStudentWalletId = CreateControlledUuid("00000001-0000-4000-8000-");
        var pidA = new BackendPidCaptureInterceptor();
        var pidCreator = new BackendPidCaptureInterceptor();
        var pidB = new BackendPidCaptureInterceptor();

        Task<EnrollmentDto> taskA;
        Task creatorTask;
        Task<EnrollmentDto> taskB;

        await using (var lockCtxX = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options))
        await using (var txX = await lockCtxX.Database.BeginTransactionAsync())
        {
            // Step 0: X locks tutor wallet T. Student wallet S does not exist yet.
            await lockCtxX.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Wallets\" WHERE \"Id\" = {tutorWallet.Id} FOR UPDATE");
            var pidX = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtxX);

            // Step 1: A starts refunding E1 and waits on T.
            taskA = Task.Run(() => CancelEnrollmentWithPidAsync(connString, enrollment1.Id, studentUser.Id, pidA));

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, pidX, () => [pidA.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), taskA);

                // Step 2: Another connection attempts to insert S (controlled UUID S < T) and commit.
                // Before fix: commits immediately. After fix: blocks on A's uncommitted ON CONFLICT INSERT (transitively on X).
                creatorTask = Task.Run(async () =>
                {
                    await using var ctx = new TutorHub.Infrastructure.Persistence.AppDbContext(
                        new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                            .UseNpgsql(connString)
                            .AddInterceptors(pidCreator)
                            .Options);
                    var now = DateTime.UtcNow;
                    await ctx.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        INSERT INTO "Wallets" ("Id", "UserId", "StudentProfileId", "AvailableBalance", "PendingBalance", "WithdrawingBalance", "CreatedAt", "UpdatedAt")
                        VALUES ({controlledStudentWalletId}, {studentUser.Id}, {student.Id}, 0, 0, 0, {now}, {now})
                        ON CONFLICT ("UserId") DO NOTHING
                        """);
                });

                await WaitForCompletedOrBlockedByAsync(pidX, creatorTask, () => pidCreator.CurrentPid, TimeSpan.FromSeconds(10), taskA);

                // Step 3: B starts refunding E2.
                // Before fix: B locks S then blocks on T after A -> deadlock 40P01 once X releases.
                // After fix: B blocks on A's uncommitted S (transitively on X) -> zero deadlock once X releases.
                taskB = Task.Run(() => CancelEnrollmentWithPidAsync(connString, enrollment2.Id, studentUser.Id, pidB));
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, pidX, () => [pidB.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), taskA, taskB);
            }
            finally
            {
                await txX.CommitAsync();
            }
        }

        await Task.WhenAll(taskA, creatorTask, taskB).WaitAsync(TimeSpan.FromSeconds(15));

        await using var verifyCtx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options);

        var studentWallets = await verifyCtx.Wallets.AsNoTracking().Where(w => w.UserId == studentUser.Id).ToListAsync();
        studentWallets.Should().ContainSingle();
        studentWallets[0].StudentProfileId.Should().Be(student.Id);
        studentWallets[0].AvailableBalance.Should().Be(1_800_000m);

        var tutorWallets = await verifyCtx.Wallets.AsNoTracking().Where(w => w.UserId == tutorUser.Id).ToListAsync();
        tutorWallets.Should().ContainSingle();
        tutorWallets[0].PendingBalance.Should().Be(0m);

        (await verifyCtx.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.WalletId == studentWallets[0].Id && wt.Type == WalletTransactionType.RefundCredit))
            .Should().Be(2);
        (await verifyCtx.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.WalletId == tutorWallets[0].Id && wt.Type == WalletTransactionType.EscrowReleaseDebit))
            .Should().Be(2);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentRefundAndWalletPayment_WhenStudentWalletInitiallyMissingAndSLessThanT_NeverDeadlocks()
    {
        var (tutorUser, tutor, tutorWallet, studentUser, student, service, _) =
            await SeedControlledHighTutorWalletPairWithoutStudentWalletAsync();

        var enrollment1 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 900_000m);
        var booking2 = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));

        var connString = Db.Database.GetConnectionString()!;
        var controlledStudentWalletId = CreateControlledUuid("00000001-0000-4000-8000-");
        var pidA = new BackendPidCaptureInterceptor();
        var pidCreator = new BackendPidCaptureInterceptor();
        var pidB = new BackendPidCaptureInterceptor();

        Task<EnrollmentDto> refundTaskA;
        Task creatorFundTask;
        Task<bool> payTaskB;

        await using (var lockCtxX = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options))
        await using (var txX = await lockCtxX.Database.BeginTransactionAsync())
        {
            await lockCtxX.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Wallets\" WHERE \"Id\" = {tutorWallet.Id} FOR UPDATE");
            var pidX = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtxX);

            refundTaskA = Task.Run(() => CancelEnrollmentWithPidAsync(connString, enrollment1.Id, studentUser.Id, pidA));

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, pidX, () => [pidA.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), refundTaskA);

                // Concurrent wallet creation + top-up funding (controlled UUID S < T).
                creatorFundTask = Task.Run(async () =>
                {
                    await using var ctx = new TutorHub.Infrastructure.Persistence.AppDbContext(
                        new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                            .UseNpgsql(connString)
                            .AddInterceptors(pidCreator)
                            .Options);
                    await using var tx = await ctx.Database.BeginTransactionAsync();
                    var now = DateTime.UtcNow;
                    await ctx.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        INSERT INTO "Wallets" ("Id", "UserId", "StudentProfileId", "AvailableBalance", "PendingBalance", "WithdrawingBalance", "CreatedAt", "UpdatedAt")
                        VALUES ({controlledStudentWalletId}, {studentUser.Id}, {student.Id}, 0, 0, 0, {now}, {now})
                        ON CONFLICT ("UserId") DO NOTHING
                        """);
                    var wallet = await ctx.Wallets
                        .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {studentUser.Id} FOR UPDATE")
                        .SingleAsync();
                    var credit = wallet.CreditAvailable(
                        1_000_000m,
                        now,
                        new WalletLedgerEntry(WalletTransactionType.TopUpCredit, "ConcurrentTopUp", wallet.Id, "Top-up during refund"));
                    ctx.WalletTransactions.Add(credit);
                    await ctx.SaveChangesAsync();
                    await tx.CommitAsync();
                });

                await WaitForCompletedOrBlockedByAsync(pidX, creatorFundTask, () => pidCreator.CurrentPid, TimeSpan.FromSeconds(10), refundTaskA);

                payTaskB = Task.Run(async () =>
                {
                    try
                    {
                        await PayBookingWithPidAsync(connString, booking2.Id, studentUser.Id, pidB);
                        return true;
                    }
                    catch (BadRequestException)
                    {
                        // Valid business outcome when PayBookingFromWallet started before student wallet was committed (0 balance).
                        return false;
                    }
                });

                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, pidX, () => [pidB.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), refundTaskA, payTaskB);
            }
            finally
            {
                await txX.CommitAsync();
            }
        }

        await Task.WhenAll(refundTaskA, creatorFundTask, payTaskB).WaitAsync(TimeSpan.FromSeconds(15));
        var paid = await payTaskB;

        await using var verifyCtx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options);

        var studentWallets = await verifyCtx.Wallets.AsNoTracking().Where(w => w.UserId == studentUser.Id).ToListAsync();
        studentWallets.Should().ContainSingle();
        var tutorWallets = await verifyCtx.Wallets.AsNoTracking().Where(w => w.UserId == tutorUser.Id).ToListAsync();
        tutorWallets.Should().ContainSingle();

        (await verifyCtx.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollment1.Id)).Status.Should().Be(EnrollmentStatus.Cancelled);

        if (paid)
        {
            // Funded 1,000k + refunded 900k - paid 900k = 1,000k; Tutor pending: 900k - 900k + 900k = 900k.
            studentWallets[0].AvailableBalance.Should().Be(1_000_000m);
            tutorWallets[0].PendingBalance.Should().Be(900_000m);
            (await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking2.Id)).Status.Should().Be(BookingStatus.Paid);
            (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking2.Id)).Should().Be(1);
            (await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == studentWallets[0].Id)).Should().Be(3);
        }
        else
        {
            // Funded 1,000k + refunded 900k = 1,900k; Tutor pending: 900k - 900k = 0; Booking2 untouched.
            studentWallets[0].AvailableBalance.Should().Be(1_900_000m);
            tutorWallets[0].PendingBalance.Should().Be(0m);
            (await verifyCtx.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking2.Id)).Status.Should().Be(BookingStatus.Holding);
            (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking2.Id)).Should().Be(0);
            (await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == studentWallets[0].Id)).Should().Be(2);
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentRefundAndWalletPayment_WhenBothWalletsAlreadyExistWithSLessThanT_BothSucceedWithoutDeadlock()
    {
        var (tutorUser, tutor, tutorWallet, studentUser, student, service, _) =
            await SeedControlledHighTutorWalletPairWithoutStudentWalletAsync();

        var studentWallet = new Wallet
        {
            Id = CreateControlledUuid("00000001-0000-4000-8000-"),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var seedTopUp = studentWallet.CreditAvailable(
            1_000_000m,
            DateTime.UtcNow,
            new WalletLedgerEntry(WalletTransactionType.TopUpCredit, "Seed", studentWallet.Id, "Initial balance"));
        Db.Wallets.Add(studentWallet);
        Db.WalletTransactions.Add(seedTopUp);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var enrollment1 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 900_000m);
        var booking2 = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(service.Id));

        var connString = Db.Database.GetConnectionString()!;
        var pidA = new BackendPidCaptureInterceptor();
        var pidB = new BackendPidCaptureInterceptor();

        Task<EnrollmentDto> refundTask;
        Task<PayBookingFromWalletResultDto> payTask;

        await using (var lockCtxX = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options))
        await using (var txX = await lockCtxX.Database.BeginTransactionAsync())
        {
            // Hold T; both A and B lock S first (S < T), so one holds S waiting on T and the other queues on S -> A -> X.
            await lockCtxX.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Wallets\" WHERE \"Id\" = {tutorWallet.Id} FOR UPDATE");
            var pidX = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtxX);

            refundTask = Task.Run(() => CancelEnrollmentWithPidAsync(connString, enrollment1.Id, studentUser.Id, pidA));
            payTask = Task.Run(() => PayBookingWithPidAsync(connString, booking2.Id, studentUser.Id, pidB));

            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, pidX, () => [pidA.CurrentPid, pidB.CurrentPid], expectedWaiterCount: 2, timeout: TimeSpan.FromSeconds(10), refundTask, payTask);
            }
            finally
            {
                await txX.CommitAsync();
            }
        }

        await Task.WhenAll(refundTask, payTask).WaitAsync(TimeSpan.FromSeconds(15));

        await using var verifyCtx = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options);

        var freshS = await verifyCtx.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        var freshT = await verifyCtx.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        freshS.AvailableBalance.Should().Be(1_000_000m);
        freshT.PendingBalance.Should().Be(900_000m);
        (await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == freshS.Id)).Should().Be(3);
        (await verifyCtx.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollment1.Id)).Status.Should().Be(EnrollmentStatus.Cancelled);
        (await verifyCtx.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == booking2.Id)).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ZeroRefundAndTutorWinsDispute_WhenStudentWalletMissing_DoNotCreateStudentWallet()
    {
        var (_, tutor, tutorWallet, studentUser, student, service, admin) =
            await SeedControlledHighTutorWalletPairWithoutStudentWalletAsync();

        // 1. AdminResolveDispute with TutorWinsReleaseEarning (StudentRefund = 0) must NOT create student wallet.
        var enrollment1 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 900_000m);
        var session1 = await Db.Sessions.SingleAsync(s => s.EnrollmentId == enrollment1.Id);
        var now = DateTime.UtcNow;
        session1.Schedule(now.AddHours(-3), now.AddHours(-2));
        session1.TryStartGracePeriod(now, TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var dispute = await SendAsAsync(
            studentUser.Id,
            UserRole.Student,
            new CreateDisputeCommand(session1.Id, DisputeReason.QualityIssue, "Tutor wins test case with valid evidence."));
        await SendAsAsync(
            studentUser.Id,
            UserRole.Student,
            new UploadDisputeEvidenceCommand(
                dispute.Id,
                "evidence.png",
                new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }),
                12));

        await SendAsAsync(
            admin.Id,
            UserRole.Admin,
            new AdminResolveDisputeCommand(dispute.Id, DisputeResolutionDecision.TutorWinsReleaseEarning, null, "Evidence favors tutor."));

        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse(
            "TutorWinsReleaseEarning has StudentRefund == 0 and must not create a student wallet");

        // 2. CancelSession with SessionPrice == 0 must NOT create student wallet.
        var enrollment2 = await SeedPaidActiveEnrollmentDirectlyAsync(student, tutor, service, tutorWallet, 0m);
        var zeroSession = await Db.Sessions.AsNoTracking().SingleAsync(s => s.EnrollmentId == enrollment2.Id);
        await SendAsAsync(studentUser.Id, UserRole.Student, new CancelSessionCommand(zeroSession.Id, "Zero-price session cancel"));

        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse(
            "Zero-refund session cancellation must not create a student wallet");
    }
}
