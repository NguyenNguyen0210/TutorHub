using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Abstractions.Realtime;

public interface IRealtimeNotifier
{
    Task SendRealtimeNotificationAsync(Guid userId, NotificationDto notification, CancellationToken cancellationToken = default);
    Task SendMessageRealtimeAsync(IEnumerable<Guid> participantUserIds, MessageDto message, CancellationToken cancellationToken = default);
    Task SendInboxChangedAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default);
}
