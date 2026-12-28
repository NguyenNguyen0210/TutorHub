namespace TutorHub.Api.Contracts.Wallets;

public record CreateWithdrawalRequest(
    decimal Amount,
    string? BankName = null,
    string? BankCode = null,
    string? AccountNumber = null,
    string? AccountHolderName = null,
    string? Note = null
);
