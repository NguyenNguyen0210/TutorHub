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

public class EnrollmentActivationService : IEnrollmentActivationService
{
    private readonly IAppDbContext _context;
    private readonly PlatformFeeOptions _feeOptions;

    public EnrollmentActivationService(IAppDbContext context, IOptions<PlatformFeeOptions> feeOptions)
    {
        _context = context;
        _feeOptions = feeOptions.Value;
    }

    public async Task<Enrollment> ActivateAsync(
        Booking booking,
        DateTime now,
        Wallet? lockedTutorWallet = null,
        CancellationToken cancellationToken = default)
    {
        if (booking.ServiceId == Guid.Empty)
        {
            throw new InvalidOperationException("Booking is missing ServiceId commercial reference.");
        }

        // Snapshot fee from PlatformFeeOptions (non-retroactive).
        // NO FALLBACK: a missing or malformed setting must fail loudly instead of
        // silently snapshotting a guessed rate.
        if (!_feeOptions.Rate.HasValue)
        {
            throw new InvalidOperationException(
                "Platform fee rate configuration 'PlatformFee:Rate' is missing. Configure it in appsettings.json or via PlatformFee__Rate before accepting payments.");
        }

        var feeRate = _feeOptions.Rate.Value;
        if (feeRate < 0m || feeRate >= 1m || decimal.Round(feeRate, 4) != feeRate)
        {
            throw new InvalidOperationException(
                $"Platform fee rate configuration 'PlatformFee:Rate' has invalid value '{feeRate}'. Expected a decimal in [0, 0.9999] with at most 4 decimal places.");
        }

        // Escrow holds the GROSS enrollment amount; the platform fee is only
        // removed when each session is released. Approved tutors are guaranteed
        // to have a provisioned wallet (created atomically in ApproveTutorApplication).
        // Never infer locking from EF tracking; reuse only an explicitly locked wallet
        // passed by the caller after verifying tracking in this DbContext, and enforce
        // identical UserId + TutorProfileId ownership checks across both paths before mutating state.
        Wallet? wallet;
        if (lockedTutorWallet is not null)
        {
            wallet = lockedTutorWallet;
        }
        else
        {
            wallet = await _context.Wallets
                .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {booking.TutorProfile.UserId} FOR UPDATE")
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (wallet == null)
        {
            throw new InvalidOperationException(
                $"Tutor wallet not found for TutorProfile '{booking.TutorProfileId}' (User '{booking.TutorProfile.UserId}'). Ensure tutor approval provisioned a wallet before activation.");
        }

        if (wallet.UserId != booking.TutorProfile.UserId ||
            (wallet.TutorProfileId.HasValue && wallet.TutorProfileId.Value != booking.TutorProfileId))
        {
            throw new InvalidOperationException(
                $"Tutor wallet '{wallet.Id}' does not belong to TutorProfile '{booking.TutorProfileId}' (User '{booking.TutorProfile.UserId}').");
        }

        if (lockedTutorWallet is not null &&
            _context is DbContext efContext &&
            efContext.Entry(lockedTutorWallet).State == EntityState.Detached)
        {
            throw new InvalidOperationException(
                $"Locked tutor wallet '{lockedTutorWallet.Id}' must be tracked by the current DbContext.");
        }

        if (wallet.TutorProfileId is null)
        {
            wallet.TutorProfileId = booking.TutorProfileId;
        }

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            StudentProfileId = booking.StudentProfileId,
            TutorProfileId = booking.TutorProfileId,
            ServiceId = booking.ServiceId,
            SubjectId = booking.SubjectId,
            TotalPrice = booking.TotalPrice,
            TotalSessions = booking.TotalSessions,
            SessionDurationMinutes = booking.SessionDurationMinutes,
            PlatformFeeRate = feeRate,
            CreatedAt = now
        };

        // N Unscheduled sessions with immutable pro-rata earning slices.
        var allocations = EnrollmentSessionAllocator.Allocate(booking.TotalPrice, booking.TotalSessions);
        for (var i = 0; i < booking.TotalSessions; i++)
        {
            enrollment.Sessions.Add(new Session
            {
                Id = Guid.NewGuid(),
                EnrollmentId = enrollment.Id,
                SessionNumber = i + 1,
                SessionPrice = allocations[i],
                CreatedAt = now
            });
        }

        _context.Enrollments.Add(enrollment);
        booking.Enrollment = enrollment;
        enrollment.Activate();

        var escrowLedger = wallet.CreditPending(
            booking.TotalPrice,
            now,
            new WalletLedgerEntry(
                WalletTransactionType.EscrowHoldCredit,
                ReferenceType: "Enrollment",
                ReferenceId: enrollment.Id,
                Description: $"Tạm giữ học phí hợp đồng #{enrollment.Id.ToString()[..8].ToUpper()}"));
        _context.WalletTransactions.Add(escrowLedger);

        return enrollment;
    }
}
