using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Disputes;

public record CreateDisputeRequest(
    Guid SessionId,
    DisputeReason Reason,
    string Description
);
