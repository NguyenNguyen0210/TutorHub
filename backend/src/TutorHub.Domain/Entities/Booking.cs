using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public class Booking
{
    public Guid Id { get; set; }

    // Student
    public Guid StudentProfileId { get; set; }
    public StudentProfile StudentProfile { get; set; } = default!;

    // Tutor
    public Guid TutorProfileId { get; set; }
    public TutorProfile TutorProfile { get; set; } = default!;

    // Subject
    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = default!;

    // Commercial Terms Snapshot from Service (Service-based commerce only)
    public Guid ServiceId { get; set; }
    public Service Service { get; set; } = default!;

    public decimal TotalPrice { get; set; }
    public int TotalSessions { get; set; }
    public int SessionDurationMinutes { get; set; }

    // Lifecycle
    public BookingStatus Status { get; private set; } = BookingStatus.Holding;

    // Temporary holding (15m checkout lock)
    public DateTime? HoldingExpiresAt { get; set; }

    // Confirmation
    public DateTime? ConfirmedAt { get; set; }

    // Completion
    public DateTime? CompletedAt { get; set; }

    // Cancellation
    public DateTime? CancelledAt { get; set; }
    public CancelledBy? CancelledBy { get; set; }
    public string? CancellationReason { get; set; }

    public DateTime CreatedAt { get; set; }

    // Relationships
    // a booking owns MANY transactions (initial payment + per-session
    // payouts + refunds/reversals). The previous 1:1 mapping + unique index made
    // the 2nd payout of any package fail and corrupted tracking via orphan deletion.
    public Enrollment? Enrollment { get; set; }
    public ICollection<Transaction> Transactions { get; set; }
        = new List<Transaction>();

    public ICollection<Report> Reports { get; set; }
        = new List<Report>();

    // =======================================================
    // Domain Methods
    // =======================================================

    public void MarkPaid(DateTime now)
    {
        if (Status != BookingStatus.Holding)
        {
            throw new InvalidOperationException($"Cannot mark booking as paid in '{Status}' status.");
        }

        Status = BookingStatus.Paid;
        HoldingExpiresAt = null;
        ConfirmedAt = now;
    }

    public bool CanCancel(CancelledBy actor)
    {
        // Booking-level cancellation is only valid for the unpaid 15-minute
        // Holding checkout. Once Paid, an Enrollment + escrow exist and all
        // cancellation/refund must go through Enrollment.Cancel (pro-rata) so
        // sessions and wallet stay consistent.
        if (Status != BookingStatus.Holding)
        {
            return false;
        }

        // The tutor has no action on an unpaid student checkout hold.
        return actor != Enums.CancelledBy.Tutor;
    }

    public void Expire(DateTime now)
    {
        if (Status != BookingStatus.Holding)
        {
            throw new InvalidOperationException($"Cannot expire booking in '{Status}' status.");
        }

        Status = BookingStatus.Expired;
        CancelledBy = Enums.CancelledBy.System;
        CancellationReason = "HoldingExpired";
        CancelledAt = now;
    }

    public void Cancel(CancelledBy actor, string? reason, DateTime now)
    {
        if (!CanCancel(actor))
        {
            throw new InvalidOperationException($"Cannot cancel booking in '{Status}' status.");
        }

        Status = BookingStatus.Cancelled;
        CancelledBy = actor;
        CancellationReason = reason;
        CancelledAt = now;
    }

    /// <summary>
    /// Only system-expired holdings (including legacy <c>Cancelled + System</c> rows)
    /// may be revived when a late successful gateway callback arrives.
    /// Deliberate Student or Admin cancellations are never overturned.
    /// </summary>
    public bool CanReactivateForPayment()
        => (Status == BookingStatus.Expired || Status == BookingStatus.Cancelled)
           && CancelledBy == Enums.CancelledBy.System;

    /// <summary>
    /// Revives a booking that the system auto-expired when the checkout hold
    /// timed out, when a successful gateway IPN arrives after expiry.
    /// </summary>
    public void ReactivateForPayment(DateTime now)
    {
        if (!CanReactivateForPayment())
        {
            throw new InvalidOperationException(
                "Only system-expired (HoldingExpired) bookings can be reactivated for payment.");
        }

        Status = BookingStatus.Paid;
        HoldingExpiresAt = null;
        CancelledAt = null;
        CancelledBy = null;
        CancellationReason = null;
        ConfirmedAt = now;
    }
}
