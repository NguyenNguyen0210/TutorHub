using MediatR;
using TutorHub.Application.Features.TutorApplications.DTOs;

namespace TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;

public record ApproveTutorApplicationCommand(
    Guid ApplicationId
) : IRequest<AdminTutorApplicationDto>;
