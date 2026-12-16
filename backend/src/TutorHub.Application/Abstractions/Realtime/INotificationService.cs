using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Abstractions.Realtime;

public interface INotificationService
{
    Task SendRealtimeNotificationAsync(Guid userId, NotificationDto notification, CancellationToken cancellationToken = default);
    Task SendInboxChangedAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default);
}
