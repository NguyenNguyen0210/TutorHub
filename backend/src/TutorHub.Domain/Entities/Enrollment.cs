using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public class Enrollment
{
    // Identity
    public Guid Id { get; set; }

    // --- Commercial Provenance ---
    // Reference to the purchase order
    public Guid BookingId { get; set; }
    public Booking Booking { get; set; } = default!;

    // --- Participants ---
    public Guid StudentProfileId { get; set; }
    public StudentProfile StudentProfile { get; set; } = default!;

    public Guid TutorProfileId { get; set; }
    public TutorProfile TutorProfile { get; set; } = default!;

    // --- Service Provenance (reference only, NOT source of truth for pricing) ---
    public Guid ServiceId { get; set; }
    public Service Service { get; set; } = default!;

    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = default!;

    // --- Immutable Learning Contract Snapshot ---
    // Set once at creation. Never recalculated from Service.
    public decimal TotalPrice { get; set; }
    public int TotalSessions { get; set; }
    public int SessionDurationMinutes { get; set; }

    // --- Platform Fee Snapshot ---
    // Assigned from configuration (PlatformFeeRate) at activation time
    // (EnrollmentActivationService). Snapshotted permanently so the agreement is immutable.
    public decimal PlatformFeeRate { get; set; }

    // --- Progress (mutable, tracks completion) ---
    public int CompletedSessions { get; private set; } = 0;

    // --- Lifecycle (Pending → Active → Completed / Cancelled) ---
    public EnrollmentStatus Status { get; private set; } = EnrollmentStatus.Pending;

    // --- Timestamps ---
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public CancelledBy? CancelledBy { get; private set; }
    public string? CancellationReason { get; private set; }

    // --- Sessions ---
    public ICollection<Session> Sessions { get; set; } = new List<Session>();

    // --- Review (1:0..1) ---
    public Review? Review { get; set; }

    // =======================================================
    // Domain Methods
    // =======================================================

    /// <summary>
    /// Activates a Pending enrollment after payment escrow is recorded.
    /// Only valid from Pending.
    /// </summary>
    public void Activate()
    {
        if (Status != EnrollmentStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Cannot activate an enrollment in '{Status}' status. Only Pending enrollments can be activated.");
        }

        Status = EnrollmentStatus.Active;
    }

    /// <summary>
    /// Records that a specific Session has been completed.
    /// Throws if the Enrollment is not Active, or if the session has already been recorded.
    /// Automatically transitions Enrollment to Completed when all sessions are done.
    /// </summary>
    public void RecordCompletedSession(Guid sessionId, DateTime? now = null)
    {
        if (Status != EnrollmentStatus.Active)
        {
            throw new InvalidOperationException(
                $"Cannot record session completion for an enrollment in '{Status}' status.");
        }

        // Guard: check that session belongs to this Enrollment and is actually Completed
        var session = Sessions.FirstOrDefault(s => s.Id == sessionId)
            ?? throw new InvalidOperationException(
                $"Session '{sessionId}' does not belong to this enrollment.");

        if (session.Status != SessionStatus.Completed)
        {
            throw new InvalidOperationException(
                $"Session '{sessionId}' is not in Completed status. Cannot record completion.");
        }

        EvaluateCompletion(now);
    }

    /// <summary>
    /// Recomputes progress and completes the Enrollment once every Session is
    /// resolved (Completed or Cancelled) and at least one Session was actually
    /// delivered. A single cancelled Session must not block completion
    ///. An all-cancelled enrollment is an early
    /// termination and is intentionally NOT auto-completed here; it must go
    /// through cancellation.
    /// </summary>
    public void EvaluateCompletion(DateTime? now = null)
    {
        if (Status != EnrollmentStatus.Active)
        {
            return;
        }

        CompletedSessions = Sessions.Count(s => s.Status == SessionStatus.Completed);
        var resolvedSessions = Sessions.Count(s =>
            s.Status == SessionStatus.Completed || s.Status == SessionStatus.Cancelled);

        if (CompletedSessions >= 1 && resolvedSessions >= TotalSessions)
        {
            Status = EnrollmentStatus.Completed;
            CompletedAt = now ?? DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Cancels the Enrollment and all remaining (non-Completed) sessions.
    /// Valid from Pending (before activation) or Active.
    /// Calculates refundable amount based on unearned sessions.
    /// Returns the RefundAmount to be processed by the Application layer.
    /// </summary>
    public decimal Cancel(string reason, CancelledBy? cancelledBy = null, DateTime? now = null)
    {
        if (Status != EnrollmentStatus.Active && Status != EnrollmentStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Cannot cancel an enrollment in '{Status}' status.");
        }

        var effectiveNow = now ?? DateTime.UtcNow;

        // Cancel all non-completed and not-already-cancelled sessions
        var newlyCancelledSessions = Sessions
            .Where(s => s.Status != SessionStatus.Completed && s.Status != SessionStatus.Cancelled)
            .ToList();

        // Validate every escrow allocation before mutating the tracked enrollment or
        // any session. A started session must not be refunded while awaiting the job.
        foreach (var session in newlyCancelledSessions)
        {
            session.EnsureCanCancelFromEnrollment(effectiveNow);
        }

        Status = EnrollmentStatus.Cancelled;
        CancelledAt = effectiveNow;
        CancellationReason = reason;
        CancelledBy = cancelledBy;

        foreach (var session in newlyCancelledSessions)
        {
            session.CancelFromEnrollment(effectiveNow);
        }

        // Refund matches exactly the unearned, unrefunded sessions' escrow allocations
        return newlyCancelledSessions.Sum(s => s.SessionPrice);
    }
}
