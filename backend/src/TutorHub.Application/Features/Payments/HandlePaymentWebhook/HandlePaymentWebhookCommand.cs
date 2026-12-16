using MediatR;
using TutorHub.Application.Abstractions.Payments;

namespace TutorHub.Application.Features.Payments.HandlePaymentWebhook;

public record HandlePaymentWebhookCommand(
    IReadOnlyDictionary<string, string> Parameters
) : IRequest<PaymentWebhookAck>;
