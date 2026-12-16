using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Payments.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Payments.GetPaymentResult;

public class GetPaymentResultQueryHandler : IRequestHandler<GetPaymentResultQuery, PaymentResultDto>
{
    private readonly IAppDbContext _context;
    private readonly IPaymentGateway _paymentGateway;

    public GetPaymentResultQueryHandler(IAppDbContext context, IPaymentGateway paymentGateway)
    {
        _context = context;
        _paymentGateway = paymentGateway;
    }

    public async Task<PaymentResultDto> Handle(GetPaymentResultQuery request, CancellationToken cancellationToken)
    {
        var parsed = _paymentGateway.VerifyAndParseCallback(request.Parameters);

        if (!parsed.IsVerified)
        {
            request.Parameters.TryGetValue("vnp_TxnRef", out var rawRef);
            decimal rawAmt = 0;
            if (request.Parameters.TryGetValue("vnp_Amount", out var amtStr) &&
                long.TryParse(amtStr, NumberStyles.None, CultureInfo.InvariantCulture, out var rawMinor) &&
                rawMinor > 0)
            {
                rawAmt = rawMinor / 100m;
            }

            return new PaymentResultDto(
                Success: false,
                Message: parsed.Error == PaymentCallbackError.InvalidSignature
                    ? "Invalid security checksum signature."
                    : "Invalid payment callback parameters.",
                BookingId: Guid.Empty,
                MerchantReference: rawRef ?? string.Empty,
                TransactionNo: null,
                Amount: rawAmt
            );
        }

        // Read-Only mode (NO MUTATION). The webhook rewrites the stored gateway
        // reference to a composite form, so match both the raw merchant ref and
        // the composite form.
        var transaction = await _context.Transactions
            .AsNoTracking()
            .Where(
                t => t.PaymentGatewayRef == parsed.MerchantReference
                    || t.PaymentGatewayRef == $"{parsed.MerchantReference}|{parsed.ProviderTransactionId}")
            .OrderByDescending(t => t.PaymentGatewayRef == $"{parsed.MerchantReference}|{parsed.ProviderTransactionId}")
            .FirstOrDefaultAsync(cancellationToken);

        if (transaction == null && (parsed.MerchantReference?.StartsWith("TOPUP", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            var topUp = await _context.TopUpRequests.AsNoTracking()
                .FirstOrDefaultAsync(t => t.TransferReference == parsed.MerchantReference, cancellationToken);
            var confirmed = topUp?.Status == TopUpRequestStatus.Confirmed &&
                topUp.Amount == parsed.Amount && parsed.IsSuccessful;
            var pending = topUp?.Status == TopUpRequestStatus.Pending &&
                topUp.Amount == parsed.Amount && parsed.IsSuccessful;
            var topUpMsg = confirmed
                ? "Nạp tiền vào ví học viên thành công! Số dư khả dụng của bạn đã được cập nhật."
                : pending
                    ? "Cổng thanh toán đã báo thành công; hệ thống đang xác nhận số dư ví."
                    : "Giao dịch nạp tiền chưa được xác nhận hoặc không thành công.";

            return new PaymentResultDto(
                Success: confirmed,
                Message: topUpMsg,
                BookingId: Guid.Empty,
                MerchantReference: parsed.MerchantReference ?? string.Empty,
                TransactionNo: parsed.ProviderTransactionId,
                Amount: parsed.Amount,
                Status: confirmed ? "Completed" : pending ? "Pending" : "Failed"
            );
        }

        var bookingId = transaction?.BookingId ?? Guid.Empty;

        var validAttempt = parsed.IsSuccessful && transaction != null
            && transaction.Type == TransactionType.BookingPayment && transaction.Amount == parsed.Amount;
        var lateRefund = validAttempt
            ? await _context.Transactions.AsNoTracking()
                .Where(t => t.BookingId == bookingId
                    && t.Type == TransactionType.StudentRefund
                    && t.PaymentGatewayRef == $"LateIpnRefund-{transaction!.Id:N}")
                .Select(t => new { t.Status, t.SettlementRequired })
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        var refunded = lateRefund != null && lateRefund.Status == TransactionStatus.Succeeded && !lateRefund.SettlementRequired;
        var refundPending = lateRefund != null && !refunded;
        var confirmedPayment = validAttempt && lateRefund == null
            && transaction!.Status is TransactionStatus.Held or TransactionStatus.Released
            && await _context.Bookings.AsNoTracking().AnyAsync(
                b => b.Id == bookingId && b.Status == BookingStatus.Paid, cancellationToken)
            && await _context.Enrollments.AsNoTracking().AnyAsync(
                e => e.BookingId == bookingId, cancellationToken);
        var pendingPayment = validAttempt && lateRefund == null && transaction!.Status == TransactionStatus.Pending;
        var status = confirmedPayment ? "Completed"
            : refunded ? "Refunded"
            : refundPending ? "RefundPending"
            : pendingPayment ? "Pending"
            : "Failed";
        var message = status switch
        {
            "Completed" => "Thanh toán đã được xác nhận. Khóa học của bạn đã được kích hoạt.",
            "Pending" => "Giao dịch đang chờ xác nhận. Vui lòng kiểm tra lại sau ít phút.",
            "RefundPending" => "Khoản thanh toán này đã được ghi nhận và đang chờ hoàn tiền. Vui lòng giữ mã giao dịch để theo dõi.",
            "Refunded" => "Khoản thanh toán này đã được hoàn tiền thành công.",
            _ => "Chưa thể xác nhận giao dịch thanh toán. Vui lòng kiểm tra lại hoặc liên hệ hỗ trợ."
        };

        return new PaymentResultDto(
            Success: confirmedPayment,
            Message: message,
            BookingId: bookingId,
            MerchantReference: parsed.MerchantReference ?? string.Empty,
            TransactionNo: parsed.ProviderTransactionId,
            Amount: parsed.Amount,
            Status: status
        );
    }
}
