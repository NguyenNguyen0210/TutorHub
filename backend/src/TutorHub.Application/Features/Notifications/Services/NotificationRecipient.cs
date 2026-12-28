namespace TutorHub.Application.Features.Notifications;

internal sealed record NotificationRecipient(
    Guid UserId,
    string Title,
    string Message,
    bool? IsCriticalOverride = null);
