using TutorHub.Api.Contracts.Payments;
using TutorHub.Api.Idempotency;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Payments.DTOs;
using TutorHub.Application.Features.Payments.GetPaymentResult;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;

namespace TutorHub.Api.Controllers;

[ApiController]
[Route("api/v1/payments")]
public class PaymentsController : ControllerBase
{
    private readonly ISender _sender;

    public PaymentsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Generate a secured VNPay Sandbox Payment URL for a holding booking (Student only).
    /// </summary>
    [Authorize(Roles = "Student")]
    [HttpPost("vnpay/create-url")]
    [Idempotent(ExpirationHours = 1)]
    [ProducesResponseType(typeof(ApiResponse<PaymentRedirectDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateVnPayPaymentUrl(
        [FromBody] InitiatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

        var command = new InitiatePaymentCommand(
            BookingId: request.BookingId,
            IpAddress: ipAddress
        );

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<PaymentRedirectDto>.SuccessResult(result, "VNPay payment URL generated successfully."));
    }

    /// <summary>
    /// Pay for an active booking holding directly using Student Wallet balance (Student only).
    /// </summary>
    [Authorize(Roles = "Student")]
    [HttpPost("{bookingId:guid}/wallet")]
    [Idempotent]
    [ProducesResponseType(typeof(ApiResponse<PayBookingFromWalletResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PayFromWallet(
        [FromRoute] Guid bookingId,
        CancellationToken cancellationToken)
    {
        var command = new PayBookingFromWalletCommand(bookingId);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<PayBookingFromWalletResultDto>.SuccessResult(result, "Payment successful. Enrollment activated."));
    }

    /// <summary>
    /// Verify the signed browser return callback and read current settlement state from the database.
    /// Per VNPay 2.1.0 specification, Return URL is strictly read-only; IPN is the canonical state writer.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("vnpay/return")]
    [ProducesResponseType(typeof(ApiResponse<PaymentResultDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ProcessVnPayReturn(CancellationToken cancellationToken)
    {
        var parameters = ExtractQueryParameters();
        var result = await _sender.Send(new GetPaymentResultQuery(parameters), cancellationToken);
        return Ok(ApiResponse<PaymentResultDto>.SuccessResult(result, result.Message));
    }

    /// <summary>
    /// VNPay Server-to-Server Instant Payment Notification (IPN) Webhook (Atomic and Idempotent Mutation).
    /// </summary>
    [AllowAnonymous]
    [HttpGet("vnpay/ipn")]
    [ProducesResponseType(typeof(PaymentWebhookAckDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ProcessVnPayIpn(CancellationToken cancellationToken)
    {
        var parameters = ExtractQueryParameters();
        var command = new HandlePaymentWebhookCommand(parameters);
        var result = await _sender.Send(command, cancellationToken);

        // VNPay expects exact JSON structure: { "RspCode": "00", "Message": "Confirm Success" }
        return Ok(new PaymentWebhookAckDto(
            RspCode: result.Code,
            Message: result.Message
        ));
    }

    private Dictionary<string, string> ExtractQueryParameters()
    {
        var dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Request.Query.Keys)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                dictionary[key] = Request.Query[key].ToString();
            }
        }
        return dictionary;
    }

}
