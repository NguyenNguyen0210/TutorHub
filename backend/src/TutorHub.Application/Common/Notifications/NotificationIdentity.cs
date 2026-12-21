using TutorHub.Domain.Entities;

namespace TutorHub.Application.Common.Notifications;

public static class NotificationIdentity
{
    public static string ForEvent(Notice notice) => notice switch
    {
        SessionReminderDueNotice e => $"session:{e.SessionId}:start:{e.StartAt.Ticks}",
        GracePeriodStartedNotice e => $"session:{e.SessionId}:grace:{e.GracePeriodEndsAt.Ticks}",
        GracePeriodClosingSoonNotice e => $"session:{e.SessionId}:grace:{e.GracePeriodEndsAt.Ticks}",
        _ => $"event:{notice.EventId}"
    };

    // Older workers could emit separate event IDs for the same grace reminder.
    // Keep one row without deleting history; apply before paging/unread filtering.
    public static IQueryable<Notification> VisibleToUser(this IQueryable<Notification> notifications, Guid userId) =>
        notifications.Where(n => n.UserId == userId &&
            ((n.Type != "GracePeriodStarted" && n.Type != "GracePeriodClosingSoon") || n.DeepLink == null ||
             !notifications.Any(other => other.UserId == userId && other.Type == n.Type &&
                 other.DeepLink == n.DeepLink && other.Message == n.Message &&
                 other.CreatedAt <= n.CreatedAt.AddMinutes(5) &&
                 (other.CreatedAt > n.CreatedAt || (other.CreatedAt == n.CreatedAt && other.Id.CompareTo(n.Id) > 0)))));
}
