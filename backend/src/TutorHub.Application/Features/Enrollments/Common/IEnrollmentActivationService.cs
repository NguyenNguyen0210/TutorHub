using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Enrollments.Common;

/// <summary>
/// Shared activation of a paid Booking into an active Enrollment: snapshots the
/// platform fee, allocates N Sessions, credits the tutor wallet's
/// Pending escrow with the GROSS amount (with append-only ledger entry). The caller adds the activation notifications before committing.
/// Kept in one place so every payment-confirmation path activates identically.
/// </summary>
public interface IEnrollmentActivationService
{
    /// <summary>
    /// Activates an enrollment and credits the tutor's pending escrow wallet.
    /// Pass <paramref name="lockedTutorWallet"/> only when the caller already acquired a <c>FOR UPDATE</c>
    /// lock on that wallet in the same <see cref="IAppDbContext"/> transaction (e.g. <c>PayBookingFromWallet</c>
    /// via <c>WalletLockHelper</c>). When <c>null</c> (e.g. VNPay webhook), this method locks the tutor wallet itself.
    /// </summary>
    Task<Enrollment> ActivateAsync(
        Booking booking,
        DateTime now,
        Wallet? lockedTutorWallet = null,
        CancellationToken cancellationToken = default);
}
