using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Abstractions.Realtime;

public interface INotificationClient
{
    Task ReceiveNotification(NotificationDto notification);
    Task InboxChanged(Guid conversationId);
}
