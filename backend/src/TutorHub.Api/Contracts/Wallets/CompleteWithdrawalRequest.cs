namespace TutorHub.Api.Contracts.Wallets;

public record CompleteWithdrawalRequest(
    string BankTransferReference,
    string? ReconciliationNote = null
);
