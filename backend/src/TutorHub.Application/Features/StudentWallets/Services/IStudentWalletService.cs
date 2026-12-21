using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.StudentWallets.Services;

public interface IStudentWalletService
{
    /// <summary>
    /// Returns the student's wallet ID for non-balance operations (such as creating a Pending top-up
    /// request) without acquiring a <c>FOR UPDATE</c> lock on the wallet row. Safely provisions the
    /// wallet via <c>ON CONFLICT</c> if missing and links <c>StudentProfileId</c> on legacy wallets.
    /// </summary>
    Task<Guid> EnsureWalletIdAsync(Guid studentProfileId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Credits a refund into an already-locked (and tracked) student wallet without issuing
    /// a second FOR UPDATE query. If <paramref name="lockedStudentWallet"/> is null, safely
    /// provisions and locks a wallet for <paramref name="studentUserId"/> in the current transaction.
    /// Accepts only <see cref="Domain.Enums.WalletTransactionType.RefundCredit"/> entries without withdrawal metadata.
    /// </summary>
    Task CreditRefundAsync(
        Wallet? lockedStudentWallet,
        Guid studentProfileId,
        Guid studentUserId,
        decimal amount,
        DateTime now,
        WalletLedgerEntry entry,
        CancellationToken cancellationToken = default);
}
