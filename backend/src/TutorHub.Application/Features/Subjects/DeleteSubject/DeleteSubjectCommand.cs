using MediatR;

namespace TutorHub.Application.Features.Subjects.DeleteSubject;

public record DeleteSubjectCommand(
    Guid Id
) : IRequest<Unit>;
