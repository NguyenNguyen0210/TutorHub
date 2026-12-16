using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.ProcessWithdrawal;

public record ProcessWithdrawalCommand(
    Guid WithdrawalId,
    UserRole? ExpectedOwnerRole = null
) : IRequest<WithdrawalDto>;
