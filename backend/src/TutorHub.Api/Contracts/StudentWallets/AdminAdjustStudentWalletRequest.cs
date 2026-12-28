using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.StudentWallets;

public record AdminAdjustStudentWalletRequest(
    Guid StudentWalletId,
    decimal Amount,
    FinancialDirection Direction,
    string Reason,
    Guid? ReferenceId = null,
    decimal? ExpectedAvailableBalance = null
);
