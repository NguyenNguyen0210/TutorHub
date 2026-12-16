using MediatR;

namespace TutorHub.Application.Features.Conversations.GetUnreadConversationCount;

public record GetUnreadConversationCountQuery : IRequest<int>;
