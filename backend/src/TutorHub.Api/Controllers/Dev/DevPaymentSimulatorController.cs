using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Development;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Common.Exceptions;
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
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Bookings;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Api.Controllers.Dev;

public record SimulateVnPayIpnRequest(Guid BookingId, bool Success = true);

public record SimulatedPaymentDto(
    string TxnRef,
    decimal Amount,
    bool Success,
    string AckCode,
    string AckMessage,
    string BookingStatus,
    Guid? EnrollmentId);

/// <summary>
/// Development tool: a local stand-in for the VNPay server-to-server IPN.
///
/// Locally VNPay cannot reach the API (the IPN is an outbound call from VNPay to a
/// public URL) and the browser Return URL is deliberately read-only, so without this
/// endpoint a frontend cannot walk the checkout → enrollment → session pipeline at all.
///
/// It does NOT shortcut any business rule: it signs a real VNPay-shaped callback with
/// the configured hash secret and dispatches the production
/// <see cref="HandlePaymentWebhookCommand"/>, so escrow funding, enrollment activation,
/// session allocation and idempotency behave exactly as they do for a live IPN.
///
/// Requests are processed only in Development.
/// </summary>
[ApiController]
[Route("api/v1/dev/payments")]
[AllowAnonymous]
[DevelopmentOnly]
public class DevPaymentSimulatorController : ControllerBase
{
    private readonly ISender _sender;
    private readonly IAppDbContext _context;
    private readonly VnPayOptions _vnPayOptions;

    public DevPaymentSimulatorController(
        ISender sender,
        IAppDbContext context,
        IOptions<VnPayOptions> vnPayOptions)
    {
        _sender = sender;
        _context = context;
        _vnPayOptions = vnPayOptions.Value;
    }

    /// <summary>
    /// Dispatches a signed VNPay IPN for a holding booking as if the gateway had just
    /// confirmed (or declined) the payment.
    /// </summary>
    [HttpPost("simulate-ipn")]
    [ProducesResponseType(typeof(ApiResponse<SimulatedPaymentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SimulateIpn(
        [FromBody] SimulateVnPayIpnRequest request,
        CancellationToken cancellationToken)
    {
        var booking = await _context.Bookings
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == request.BookingId, cancellationToken);

        if (booking == null)
        {
            throw new NotFoundException(nameof(booking), request.BookingId);
        }

        // The merchant reference is minted by POST /payments/vnpay/create-url.
        var paymentTransaction = await _context.GetPaymentTransactionAsync(request.BookingId, cancellationToken);

        if (paymentTransaction?.PaymentGatewayRef == null)
        {
            throw new BadRequestException(
                "This booking has no gateway attempt yet. Call POST /api/v1/payments/vnpay/create-url first.");
        }

        // A successful IPN appends "|{providerTxnNo}" to the reference; the callback must
        // carry the original merchant reference so the handler routes it correctly.
        var txnRef = paymentTransaction.PaymentGatewayRef.Split('|')[0];

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_TmnCode"] = _vnPayOptions.TmnCode,
            ["vnp_CurrCode"] = _vnPayOptions.CurrCode,
            ["vnp_TxnRef"] = txnRef,
            // Deterministic per booking so re-running the simulator stays idempotent.
            ["vnp_TransactionNo"] = BitConverter
                .ToUInt32(paymentTransaction.BookingId.ToByteArray(), 0)
                .ToString(CultureInfo.InvariantCulture),
            ["vnp_Amount"] = VnPayLibrary.FormatMinorUnits(paymentTransaction.Amount),
            ["vnp_ResponseCode"] = request.Success ? "00" : "24",
            ["vnp_TransactionStatus"] = request.Success ? "00" : "02"
        };

        var vnPay = new VnPayLibrary();
        foreach (var (key, value) in parameters)
        {
            vnPay.AddResponseData(key, value);
        }

        parameters["vnp_SecureHash"] = vnPay.CreateResponseSignature(_vnPayOptions.HashSecret);

        var ack = await _sender.Send(new HandlePaymentWebhookCommand(parameters), cancellationToken);

        var updatedBooking = await _context.Bookings
            .AsNoTracking()
            .FirstAsync(b => b.Id == request.BookingId, cancellationToken);

        var enrollmentId = await _context.Enrollments
            .AsNoTracking()
            .Where(e => e.BookingId == request.BookingId)
            .Select(e => (Guid?)e.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return Ok(ApiResponse<SimulatedPaymentDto>.SuccessResult(
            new SimulatedPaymentDto(
                TxnRef: txnRef,
                Amount: paymentTransaction.Amount,
                Success: request.Success,
                AckCode: ack.Code,
                AckMessage: ack.Message,
                BookingStatus: updatedBooking.Status.ToString(),
                EnrollmentId: enrollmentId),
            "Simulated VNPay IPN dispatched through the production webhook handler."));
    }
}
