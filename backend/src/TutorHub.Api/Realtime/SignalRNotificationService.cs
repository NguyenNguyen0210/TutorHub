using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Api.Realtime;

public class SignalRNotificationService : INotificationService
{
    private readonly IHubContext<NotificationHub, INotificationClient> _hubContext;
    private readonly ILogger<SignalRNotificationService> _logger;

    public SignalRNotificationService(
        IHubContext<NotificationHub, INotificationClient> hubContext,
        ILogger<SignalRNotificationService> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task SendRealtimeNotificationAsync(Guid userId, NotificationDto notification, CancellationToken cancellationToken = default)
    {
        try
        {
            await _hubContext.Clients.User(userId.ToString()).ReceiveNotification(notification);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push realtime notification to user {UserId}", userId);
        }
    }

    public async Task SendInboxChangedAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _hubContext.Clients.User(userId.ToString()).InboxChanged(conversationId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push inbox changed event to user {UserId} for conversation {ConversationId}", userId, conversationId);
        }
    }
}
