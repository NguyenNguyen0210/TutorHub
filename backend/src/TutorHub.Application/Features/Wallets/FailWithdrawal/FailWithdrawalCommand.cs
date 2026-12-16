using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.FailWithdrawal;

public record FailWithdrawalCommand(
    Guid WithdrawalId,
    string Reason,
    UserRole? ExpectedOwnerRole = null
) : IRequest<WithdrawalDto>;
