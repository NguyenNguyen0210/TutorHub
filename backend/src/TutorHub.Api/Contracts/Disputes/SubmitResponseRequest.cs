namespace TutorHub.Api.Contracts.Disputes;

public record SubmitResponseRequest(
    Guid SubmissionId,
    string Content
);
