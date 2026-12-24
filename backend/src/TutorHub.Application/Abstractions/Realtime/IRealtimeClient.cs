using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Abstractions.Realtime;

public interface IRealtimeClient
{
    Task ReceiveNotification(NotificationDto notification);
    Task ReceiveMessage(MessageDto message);
    Task InboxChanged(Guid conversationId);
}
