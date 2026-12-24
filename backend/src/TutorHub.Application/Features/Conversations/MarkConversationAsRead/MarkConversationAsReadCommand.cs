using MediatR;

namespace TutorHub.Application.Features.Conversations.MarkConversationAsRead;

public record MarkConversationAsReadCommand(
    Guid ConversationId,
    Guid? LastReadMessageId = null,
    Guid? FirstReadMessageId = null
) : IRequest<int>;
