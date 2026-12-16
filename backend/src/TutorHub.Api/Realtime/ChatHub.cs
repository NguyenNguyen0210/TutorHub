using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

[Authorize]
public class ChatHub : Hub<IChatClient>
{
    private readonly IAppDbContext _dbContext;
    private readonly ILogger<ChatHub> _logger;

    public ChatHub(IAppDbContext dbContext, ILogger<ChatHub> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task JoinConversation(Guid conversationId)
    {
        await EnsureConversationAccessAsync(conversationId);
        await AddToConversationGroupAsync($"conversation_{conversationId}");
    }

    public async Task LeaveConversation(Guid conversationId)
    {
        await RemoveFromConversationGroupAsync($"conversation_{conversationId}");
    }

    public async Task SendTyping(Guid conversationId)
    {
        // Same participant-or-Admin gate as JoinConversation: group membership
        // alone must not authorize broadcasts.
        var currentUserId = await EnsureConversationAccessAsync(conversationId);
        await Clients.OthersInGroup($"conversation_{conversationId}")
            .UserTyping(conversationId, currentUserId);
    }

    private async Task<Guid> EnsureConversationAccessAsync(Guid conversationId)
    {
        var currentUserId = GetCurrentUserId()
            ?? throw new HubException("User is not authenticated.");

        var participants = await _dbContext.Conversations
            .AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Select(c => new
            {
                StudentUserId = c.StudentProfile.UserId,
                TutorUserId = c.TutorProfile.UserId
            })
            .FirstOrDefaultAsync();

        if (participants == null)
        {
            throw new HubException("Conversation not found.");
        }

        var isParticipant = participants.StudentUserId == currentUserId ||
                            participants.TutorUserId == currentUserId;

        if (!isParticipant)
        {
            throw new HubException("You do not have access to this conversation.");
        }

        return currentUserId;
    }

    private Guid? GetCurrentUserId()
    {
        var claim = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? Context.UserIdentifier;
        return Guid.TryParse(claim, out var userId) ? userId : null;
    }

    // group membership rides the Redis backplane when it is on.
    // A Redis outage must not fail the handshake or a join/leave call, so transport
    // failures are logged and the connection stays usable for local delivery.
    // Group names are unchanged.
    private async Task AddToConversationGroupAsync(string groupName)
    {
        try
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to join group {GroupName}; continuing local-only", groupName);
        }
    }

    private async Task RemoveFromConversationGroupAsync(string groupName)
    {
        try
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to leave group {GroupName}; continuing local-only", groupName);
        }
    }
}
