namespace TutorHub.Api.Contracts.Conversations;

public record GetOrCreateConversationRequest(
    Guid TargetUserId
);
