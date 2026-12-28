namespace TutorHub.Api.Contracts.Wallets;

public record UpdatePayoutAccountRequest(
    string BankName,
    string? BankCode,
    string AccountNumber,
    string AccountHolderName
);
