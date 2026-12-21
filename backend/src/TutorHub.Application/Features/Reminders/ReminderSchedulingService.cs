using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Reminders;

// Call after locking the affected sessions. The caller saves the reminders with the session changes.
public static class ReminderSchedulingService
{
    public static void ScheduleClass(IAppDbContext db, Guid sessionId, DateTime startAt, DateTime now)
    {
        if (Reminder.ForClass(sessionId, startAt, now) is { } reminder)
            db.Reminders.Add(reminder);
    }

    public static async Task StartGracePeriodAsync(
        IAppDbContext db, Guid sessionId, DateTime endsAt, DateTime now, CancellationToken cancellationToken)
    {
        var missed = await db.Reminders
            .Where(r => r.SessionId == sessionId && r.Type == ReminderType.SessionStartingSoon
                && r.Status == ReminderStatus.Pending)
            .ToListAsync(cancellationToken);
        foreach (var reminder in missed)
            reminder.Expire();

        db.Reminders.Add(Reminder.ForGraceDeadline(sessionId, endsAt, now));
    }

    public static async Task CancelPendingAsync(
        IAppDbContext db, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var pending = await db.Reminders
            .Where(r => sessionIds.Contains(r.SessionId) && r.Status == ReminderStatus.Pending)
            .ToListAsync(cancellationToken);
        foreach (var reminder in pending)
            reminder.Cancel();
    }
}
