using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.StudentWallets.Services;

public interface IStudentWalletService
{
    /// <summary>
    /// Ensures a wallet row exists for <paramref name="studentUserId"/> inside the active transaction
    /// via <c>INSERT ... ON CONFLICT ("UserId") DO NOTHING</c> without locking or mutating any
    /// already-existing wallet. Call this before <c>WalletLockHelper.LockByUserIdsAsync</c> when a
    /// positive refund needs both tutor and student wallets locked in a single <c>ORDER BY "Id"</c> pass.
    /// </summary>
    Task EnsureWalletExistsAsync(
        Guid studentProfileId,
        Guid studentUserId,
        DateTime now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the student's wallet ID for non-balance operations (such as creating a Pending top-up
    /// request) without acquiring a <c>FOR UPDATE</c> lock on the wallet row. Safely provisions the
    /// wallet via <c>ON CONFLICT</c> if missing and links <c>StudentProfileId</c> on legacy wallets.
    /// </summary>
    Task<Guid> EnsureWalletIdAsync(Guid studentProfileId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Credits a refund into an already-locked (and tracked) student wallet without issuing
    /// any additional <c>FOR UPDATE</c> query. For positive amounts, <paramref name="lockedStudentWallet"/>
    /// is required and must belong to <paramref name="studentUserId"/> (and either have a null
    /// <c>StudentProfileId</c> or match <paramref name="studentProfileId"/>).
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
