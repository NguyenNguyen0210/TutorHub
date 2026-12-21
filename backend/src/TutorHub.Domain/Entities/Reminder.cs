using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public sealed class Reminder
{
    private static readonly TimeSpan ClassNotice = TimeSpan.FromHours(24);
    private static readonly TimeSpan GraceNotice = TimeSpan.FromHours(2);

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SessionId { get; private set; }
    public Session Session { get; private set; } = null!;
    public ReminderType Type { get; private set; }
    public DateTime DueAt { get; private set; }
    public ReminderStatus Status { get; private set; } = ReminderStatus.Pending;
    public DateTime CreatedAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public DateTime Deadline => DueAt + (Type == ReminderType.SessionStartingSoon ? ClassNotice : GraceNotice);

    private Reminder() { }

    public static Reminder? ForClass(Guid sessionId, DateTime startAt, DateTime now) =>
        startAt > now + ClassNotice
            ? new Reminder
            {
                SessionId = sessionId, Type = ReminderType.SessionStartingSoon,
                DueAt = startAt - ClassNotice, CreatedAt = now
            }
            : null;

    public static Reminder ForGraceDeadline(Guid sessionId, DateTime endsAt, DateTime now) =>
        new()
        {
            SessionId = sessionId, Type = ReminderType.GracePeriodClosingSoon,
            DueAt = endsAt - GraceNotice, CreatedAt = now
        };

    // Revalidate the original deadline even if a schedule changed after the scan.
    public bool IsCurrent(Session session) => SessionId == session.Id && (Type switch
    {
        ReminderType.SessionStartingSoon => session.Status == SessionStatus.Scheduled
            && session.StartAt == Deadline,
        ReminderType.GracePeriodClosingSoon => session.Status == SessionStatus.AwaitingPayout
            && session.GracePeriodEndsAt == Deadline
            && !session.HasIssueReport && !session.IsPayoutReleased && !session.IsPayoutBlocked,
        _ => false
    });

    public void Cancel()
    {
        if (Status == ReminderStatus.Pending)
            Status = ReminderStatus.Cancelled;
    }

    public void Expire()
    {
        if (Status == ReminderStatus.Pending)
            Status = ReminderStatus.Expired;
    }

    public void MarkProcessed(DateTime now)
    {
        if (Status != ReminderStatus.Pending || DueAt > now)
            throw new InvalidOperationException("Only a pending reminder that is due can be processed.");

        Status = ReminderStatus.Processed;
        ProcessedAt = now;
    }
}
