using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;
using TutorHub.Application.Features.Enrollments.GetMyEnrollments;
using TutorHub.Application.Features.Payments.DTOs;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Payments.VnPay;

namespace TutorHub.Api.IntegrationTests;

public class PaymentReturnFlowTests : IntegrationTestBase
{
    public PaymentReturnFlowTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private async Task<(PaymentRedirectDto Payment, Guid TutorId, Guid StudentUserId)> CreateCheckoutAsync()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        return (await SendAsync(new InitiatePaymentCommand(booking.Id, "127.0.0.1")), tutor.Id, studentUser.Id);
    }

    private string SignedCallbackUrl(
        string path,
        string reference,
        decimal amount = 900_000m,
        string responseCode = "00",
        string? transactionStatus = null,
        string transactionNo = "987654321",
        string? amountOverride = null)
    {
        var options = Factory.Services.GetRequiredService<IOptions<VnPayOptions>>().Value;
        var parameters = new VnPayLibrary();
        parameters.AddRequestData("vnp_TmnCode", options.TmnCode);
        parameters.AddRequestData("vnp_CurrCode", "VND");
        parameters.AddRequestData("vnp_TxnRef", reference);
        parameters.AddRequestData("vnp_Amount", amountOverride ?? VnPayLibrary.FormatMinorUnits(amount));
        parameters.AddRequestData("vnp_ResponseCode", responseCode);
        if (transactionStatus is not null)
        {
            parameters.AddRequestData("vnp_TransactionStatus", transactionStatus);
        }
        else
        {
            parameters.AddRequestData("vnp_TransactionStatus", responseCode == "00" ? "00" : "02");
        }
        parameters.AddRequestData("vnp_TransactionNo", transactionNo);
        return parameters.CreateRequestUrl(path, options.HashSecret);
    }

    private static async Task<JsonElement> ReadResult(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data");
    }

    private static async Task<JsonElement> CallIpnAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task DashboardSummary_ReturnsTutorPhotoAndActualReleasedAndRefundedTuition()
    {
        var (payment, tutorId, _) = await CreateCheckoutAsync();
        var tutor = await Db.TutorProfiles.Include(t => t.User).SingleAsync(t => t.Id == tutorId);
        tutor.User.AvatarUrl = "/test/tutor-photo.png";
        await Db.SaveChangesAsync();

        using var client = Factory.CreateClient();
        var ipnAck = await CallIpnAsync(client, SignedCallbackUrl("/api/v1/payments/vnpay/ipn", payment.MerchantReference));
        ipnAck.GetProperty("RspCode").GetString().Should().Be("00");

        var initial = (await SendAsync(new GetMyEnrollmentsQuery(PageSize: 100))).Items
            .Single(e => e.BookingId == payment.BookingId);
        initial.TutorAvatarUrl.Should().Be("/test/tutor-photo.png");
        initial.TutorUserId.Should().Be(tutor.UserId);
        initial.ReleasedAmount.Should().Be(0);
        initial.RefundedAmount.Should().Be(0);

        Db.ChangeTracker.Clear();
        var enrollment = await Db.Enrollments.Include(e => e.Sessions)
            .Include(e => e.StudentProfile).ThenInclude(s => s.User)
            .Include(e => e.TutorProfile).ThenInclude(t => t.User)
            .SingleAsync(e => e.BookingId == payment.BookingId);
        await SeedHelper.CompleteAndReleasePayoutAsync(Db, enrollment.Sessions.First());
        var refund = TutorHub.Domain.Entities.Transaction.CreateRefund(
            payment.BookingId, null, null, null, 200_000m, "TEST-DASHBOARD-REFUND", "Test refund", DateTime.UtcNow);
        refund.Status = TransactionStatus.Succeeded;
        var failed = TutorHub.Domain.Entities.Transaction.CreateRefund(
            payment.BookingId, null, null, null, 100_000m, "TEST-DASHBOARD-FAILED", "Failed refund", DateTime.UtcNow);
        failed.Status = TransactionStatus.Failed;
        Db.Transactions.AddRange(refund, failed);
        await Db.SaveChangesAsync();

        var updated = (await SendAsync(new GetMyEnrollmentsQuery(PageSize: 100))).Items
            .Single(e => e.BookingId == payment.BookingId);
        updated.CompletedSessions.Should().Be(1);
        updated.ReleasedAmount.Should().Be(300_000m);
        updated.RefundedAmount.Should().Be(200_000m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task VerifiedReturn_WithoutIpn_RemainsReadOnlyPendingAndDoesNotActivateCourse()
    {
        var (payment, tutorId, _) = await CreateCheckoutAsync();
        using var client = Factory.CreateClient();

        // 1. Browser returns BEFORE IPN arrives -> read-only Pending; no DB mutation.
        var returnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/return", payment.MerchantReference);
        var pendingResult = await ReadResult(client, returnUrl);
        pendingResult.GetProperty("success").GetBoolean().Should().BeFalse();
        pendingResult.GetProperty("status").GetString().Should().Be("Pending");
        pendingResult.GetProperty("bookingId").GetGuid().Should().Be(payment.BookingId);

        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == payment.BookingId))
            .Status.Should().Be(BookingStatus.Holding);
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == payment.BookingId)).Should().BeFalse();
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutorId))
            .PendingBalance.Should().Be(0m);

        // 2. IPN arrives AFTER Return -> settles atomically and returns PascalCase RspCode/Message.
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", payment.MerchantReference);
        var firstAck = await CallIpnAsync(client, ipnUrl);
        firstAck.TryGetProperty("RspCode", out var rspCode).Should().BeTrue();
        firstAck.TryGetProperty("Message", out var message).Should().BeTrue();
        firstAck.TryGetProperty("rspCode", out _).Should().BeFalse("VNPay 2.1.0 requires PascalCase RspCode");
        firstAck.TryGetProperty("message", out _).Should().BeFalse("VNPay 2.1.0 requires PascalCase Message");
        rspCode.GetString().Should().Be("00");
        message.GetString().Should().Be("Confirm Success");

        // 3. User clicks "Kiểm tra lại giao dịch" (re-calls Return) -> Completed!
        var completedResult = await ReadResult(client, returnUrl);
        completedResult.GetProperty("success").GetBoolean().Should().BeTrue();
        completedResult.GetProperty("status").GetString().Should().Be("Completed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "CriticalFlow")]
    public async Task IpnBeforeReturn_ActivatesCourseOnce_AndDuplicateIpnDoesNotDoubleFundEscrow(bool holdExpired)
    {
        var (payment, tutorId, _) = await CreateCheckoutAsync();
        if (holdExpired)
        {
            var booking = await Db.Bookings.SingleAsync(b => b.Id == payment.BookingId);
            booking.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await Db.SaveChangesAsync();
            await SendAsync(new ProcessBookingTimeoutsCommand());
        }

        using var client = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", payment.MerchantReference);
        var returnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/return", payment.MerchantReference);

        // 1. IPN settles first (including late IPN on expired hold).
        var firstAck = await CallIpnAsync(client, ipnUrl);
        firstAck.GetProperty("RspCode").GetString().Should().Be("00");

        // 2. Browser Return arrives after IPN -> immediately Completed.
        var result = await ReadResult(client, returnUrl);
        result.GetProperty("success").GetBoolean().Should().BeTrue();
        result.GetProperty("status").GetString().Should().Be("Completed");
        result.GetProperty("bookingId").GetGuid().Should().Be(payment.BookingId);

        var enrollment = await Db.Enrollments.AsNoTracking().Include(e => e.Sessions)
            .SingleAsync(e => e.BookingId == payment.BookingId);
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.Sessions.Should().HaveCount(3);
        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == payment.BookingId))
            .Status.Should().Be(BookingStatus.Paid);

        // 3. Duplicate IPN returns RspCode = "02" and never funds escrow twice.
        var duplicateAck = await CallIpnAsync(client, ipnUrl);
        duplicateAck.GetProperty("RspCode").GetString().Should().Be("02");
        duplicateAck.GetProperty("Message").GetString().Should().Be("Order already confirmed");

        (await Db.Enrollments.AsNoTracking().CountAsync(e => e.BookingId == payment.BookingId)).Should().Be(1);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutorId))
            .PendingBalance.Should().Be(900_000m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task DuplicateTopUpIpn_CreditsStudentWalletExactlyOnce()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);

        var topUp = await SendAsync(new CreateVnPayTopUpCommand(500_000m, "127.0.0.1"));
        topUp.PaymentUrl.Should().Contain($"Nap+tien+vi+TutorHub+{topUp.MerchantReference}");

        using var client = Factory.CreateClient();
        var ipnUrl = SignedCallbackUrl("/api/v1/payments/vnpay/ipn", topUp.MerchantReference, amount: 500_000m, transactionNo: "777888999");

        var firstAck = await CallIpnAsync(client, ipnUrl);
        firstAck.GetProperty("RspCode").GetString().Should().Be("00");

        var secondAck = await CallIpnAsync(client, ipnUrl);
        secondAck.GetProperty("RspCode").GetString().Should().Be("02");
        secondAck.GetProperty("Message").GetString().Should().Be("Order already confirmed");

        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        wallet.AvailableBalance.Should().Be(500_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == wallet.Id && wt.Type == WalletTransactionType.TopUpCredit))
            .Should().Be(1);
    }

    [Theory]
    [InlineData("invalid-signature", "97")]
    [InlineData("missing-status", "99")]
    [InlineData("invalid-amount-format", "99")]
    [InlineData("wrong-amount", "04")]
    [InlineData("unknown-attempt", "01")]
    public async Task InvalidCallbacks_AreRejectedByBothIpnAndReturnWithoutActivating(string scenario, string expectedIpnCode)
    {
        var (payment, tutorId, _) = await CreateCheckoutAsync();

        string BuildUrl(string path)
        {
            var url = SignedCallbackUrl(
                path,
                reference: scenario == "unknown-attempt" ? "UNKNOWN-REFERENCE" : payment.MerchantReference,
                amount: scenario == "wrong-amount" ? 1m : 900_000m,
                responseCode: "00",
                transactionStatus: scenario == "missing-status" ? "" : "00",
                amountOverride: scenario == "invalid-amount-format" ? "90000000.00" : null);

            return scenario == "invalid-signature" ? url + "corrupted" : url;
        }

        using var client = Factory.CreateClient();
        var ipnAck = await CallIpnAsync(client, BuildUrl("/api/v1/payments/vnpay/ipn"));
        ipnAck.GetProperty("RspCode").GetString().Should().Be(expectedIpnCode);

        var returnResult = await ReadResult(client, BuildUrl("/api/v1/payments/vnpay/return"));
        returnResult.GetProperty("success").GetBoolean().Should().BeFalse();

        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == payment.BookingId)).Should().BeFalse();
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutorId))
            .PendingBalance.Should().Be(0m);
    }

    [Fact]
    public async Task LateIpnAfterStudentCancellation_RecordsRefund_AndReturnReportsRefundPending()
    {
        var (payment, _, _) = await CreateCheckoutAsync();
        await SendAsync(new CancelBookingCommand(payment.BookingId, "Changed plans"));

        using var client = Factory.CreateClient();
        var ipnAck = await CallIpnAsync(client, SignedCallbackUrl("/api/v1/payments/vnpay/ipn", payment.MerchantReference));
        ipnAck.GetProperty("RspCode").GetString().Should().Be("00");

        var result = await ReadResult(client, SignedCallbackUrl("/api/v1/payments/vnpay/return", payment.MerchantReference));
        result.GetProperty("success").GetBoolean().Should().BeFalse();
        result.GetProperty("status").GetString().Should().Be("RefundPending");
        (await Db.Enrollments.AsNoTracking().AnyAsync(e => e.BookingId == payment.BookingId)).Should().BeFalse();
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == payment.BookingId &&
            t.Type == TransactionType.StudentRefund && t.SettlementRequired)).Should().Be(1);
    }
}
