using System.Text.Json.Serialization;

namespace TutorHub.Application.Features.Payments.DTOs;

/// <summary>
/// VNPay IPN acknowledgement payload. Explicitly serialized in PascalCase
/// (<c>RspCode</c>, <c>Message</c>) per VNPay 2.1.0 specification without changing
/// the global camelCase JSON policy for other API endpoints.
/// </summary>
public record PaymentWebhookAckDto(
    [property: JsonPropertyName("RspCode")] string RspCode,
    [property: JsonPropertyName("Message")] string Message
);
