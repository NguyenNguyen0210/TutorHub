using MediatR;
using TutorHub.Application.Features.TutorApplications.DTOs;

namespace TutorHub.Application.Features.TutorApplications.RejectTutorApplication;

public record RejectTutorApplicationCommand(
    Guid ApplicationId,
    string Reason
) : IRequest<AdminTutorApplicationDto>;
