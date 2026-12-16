using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.StudentWallets.Services;

public interface IStudentWalletService
{
    Task<Wallet> GetOrCreateWalletAsync(Guid studentProfileId, DateTime now, CancellationToken cancellationToken = default);

    Task CreditRefundAsync(
        Guid studentProfileId,
        decimal amount,
        string referenceType,
        Guid? referenceId,
        string description,
        DateTime now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Credits a refund into an already-locked (and tracked) student wallet without issuing
    /// a second FOR UPDATE query. If <paramref name="lockedStudentWallet"/> is null, provisions
    /// a new wallet for <paramref name="studentUserId"/> in the current transaction.
    /// </summary>
    Task CreditRefundAsync(
        Wallet? lockedStudentWallet,
        Guid studentProfileId,
        Guid studentUserId,
        decimal amount,
        string referenceType,
        Guid? referenceId,
        string description,
        DateTime now,
        string? reason = null,
        Guid? disputeId = null,
        Guid? createdByUserId = null,
        CancellationToken cancellationToken = default);
}
