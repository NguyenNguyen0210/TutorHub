using MediatR;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;

public record AdminProcessRefundCallbackCommand(
    Guid RefundTransactionId,
    TransactionStatus Outcome, // Succeeded or Failed
    string? ProviderReference,
    string? FailureReason
) : IRequest<RefundCallbackResultDto>;
