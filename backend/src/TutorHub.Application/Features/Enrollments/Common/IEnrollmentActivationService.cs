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
    /// Pass <paramref name="tutorWallet"/> when the caller already loaded and tracked that wallet
    /// in the same <see cref="IAppDbContext"/> (e.g. <c>PayBookingFromWallet</c>). When <c>null</c>
    /// (e.g. VNPay webhook), this method loads the tutor wallet itself.
    /// </summary>
    Task<Enrollment> ActivateAsync(
        Booking booking,
        DateTime now,
        Wallet? tutorWallet = null,
        CancellationToken cancellationToken = default);
}
