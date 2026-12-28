using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public sealed record WalletLedgerEntry(
    WalletTransactionType Type,
    string? ReferenceType = null,
    Guid? ReferenceId = null,
    string? Description = null,
    string? Reason = null,
    Guid? CreatedByUserId = null,
    Guid? WithdrawalId = null,
    Guid? DisputeId = null);
