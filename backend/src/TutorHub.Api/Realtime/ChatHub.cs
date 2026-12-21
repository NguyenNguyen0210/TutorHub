using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

[Authorize]
public class ChatHub(IAppDbContext dbContext) : Hub<IChatClient>
{
    public async Task JoinConversation(Guid conversationId)
    {
        await EnsureConversationAccessAsync(conversationId);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"conversation_{conversationId}");
    }

    public Task LeaveConversation(Guid conversationId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, $"conversation_{conversationId}");

    public async Task SendTyping(Guid conversationId)
    {
        // Recheck participation on every broadcast.
        var currentUserId = await EnsureConversationAccessAsync(conversationId);
        await Clients.OthersInGroup($"conversation_{conversationId}")
            .UserTyping(conversationId, currentUserId);
    }

    private async Task<Guid> EnsureConversationAccessAsync(Guid conversationId)
    {
        var currentUserId = GetCurrentUserId()
            ?? throw new HubException("User is not authenticated.");

        var participants = await dbContext.Conversations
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
}
