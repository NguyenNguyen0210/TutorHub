using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.StudentWallets.Services;

public interface IStudentWalletService
{
    /// <summary>
    /// Ensures a wallet row exists for <paramref name="studentUserId"/> via
    /// <c>INSERT ... ON CONFLICT ("UserId") DO NOTHING</c> without mutating any
    /// already-existing wallet.
    /// </summary>
    Task EnsureWalletExistsAsync(
        Guid studentProfileId,
        Guid studentUserId,
        DateTime now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the student's wallet ID, provisioning the wallet via <c>ON CONFLICT</c>
    /// if missing and linking <c>StudentProfileId</c> on legacy wallets.
    /// </summary>
    Task<Guid> EnsureWalletIdAsync(Guid studentProfileId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Credits a refund into an already-loaded (and tracked) student wallet.
    /// For positive amounts, <paramref name="studentWallet"/> is required and must belong to
    /// <paramref name="studentUserId"/> (and either have a null <c>StudentProfileId</c> or match
    /// <paramref name="studentProfileId"/>).
    /// Accepts only <see cref="Domain.Enums.WalletTransactionType.RefundCredit"/> entries without withdrawal metadata.
    /// </summary>
    Task CreditRefundAsync(
        Wallet? studentWallet,
        Guid studentProfileId,
        Guid studentUserId,
        decimal amount,
        DateTime now,
        WalletLedgerEntry entry,
        CancellationToken cancellationToken = default);
}
