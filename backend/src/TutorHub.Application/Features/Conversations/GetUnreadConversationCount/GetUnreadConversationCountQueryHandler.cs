using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;

namespace TutorHub.Application.Features.Conversations.GetUnreadConversationCount;

public sealed class GetUnreadConversationCountQueryHandler(
    IAppDbContext dbContext,
    ICurrentUserService currentUserService) : IRequestHandler<GetUnreadConversationCountQuery, int>
{
    public async Task<int> Handle(GetUnreadConversationCountQuery request, CancellationToken cancellationToken)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = currentUserService.UserId.Value;

        return await dbContext.Messages
            .AsNoTracking()
            .Where(m => !m.IsRead
                && m.SenderUserId != currentUserId
                && (m.Conversation.StudentProfile.UserId == currentUserId
                    || m.Conversation.TutorProfile.UserId == currentUserId))
            .Select(m => m.ConversationId)
            .Distinct()
            .CountAsync(cancellationToken);
    }
}
