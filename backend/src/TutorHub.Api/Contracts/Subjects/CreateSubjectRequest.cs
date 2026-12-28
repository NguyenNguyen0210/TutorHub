namespace TutorHub.Api.Contracts.Subjects;

public record CreateSubjectRequest(
    string Name,
    Guid CategoryId
);
