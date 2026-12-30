using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;

namespace TutorHub.Application.Features.Wallets.CompleteWithdrawal;

public record CompleteWithdrawalCommand(
    Guid WithdrawalId,
    string? BankTransferReference = null,
    string? ReconciliationNote = null
) : IRequest<WithdrawalDto>;
