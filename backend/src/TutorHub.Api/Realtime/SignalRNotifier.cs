using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Api.Realtime;

public class SignalRNotifier : IRealtimeNotifier
{
    private readonly IHubContext<RealtimeHub, IRealtimeClient> _hubContext;
    private readonly ILogger<SignalRNotifier> _logger;

    public SignalRNotifier(
        IHubContext<RealtimeHub, IRealtimeClient> hubContext,
        ILogger<SignalRNotifier> logger)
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

    public async Task SendMessageRealtimeAsync(IEnumerable<Guid> participantUserIds, MessageDto message, CancellationToken cancellationToken = default)
    {
        var userIds = participantUserIds
            .Where(id => id != Guid.Empty)
            .Select(id => id.ToString())
            .Distinct()
            .ToList();

        if (userIds.Count == 0)
        {
            return;
        }

        try
        {
            await _hubContext.Clients.Users(userIds).ReceiveMessage(message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push realtime message {MessageId} for conversation {ConversationId}", message.Id, message.ConversationId);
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
