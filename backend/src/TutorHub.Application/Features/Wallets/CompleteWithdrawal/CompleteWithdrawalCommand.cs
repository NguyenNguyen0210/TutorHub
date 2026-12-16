using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.CompleteWithdrawal;

public record CompleteWithdrawalCommand(
    Guid WithdrawalId,
    string? BankTransferReference = null,
    string? ReconciliationNote = null,
    UserRole? ExpectedOwnerRole = null
) : IRequest<WithdrawalDto>;

public record CompleteWithdrawalApiRequest(string BankTransferReference, string? ReconciliationNote = null);
