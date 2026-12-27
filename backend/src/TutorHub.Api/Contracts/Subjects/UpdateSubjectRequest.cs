namespace TutorHub.Api.Contracts.Subjects;

public record UpdateSubjectRequest(
    string Name,
    Guid CategoryId,
    bool IsActive = true
);
