using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;

namespace TutorHub.Application.Features.Wallets.ProcessWithdrawal;

public record ProcessWithdrawalCommand(
    Guid WithdrawalId
) : IRequest<WithdrawalDto>;
