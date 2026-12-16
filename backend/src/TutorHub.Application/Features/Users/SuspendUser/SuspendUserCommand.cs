using MediatR;
using TutorHub.Application.Features.Users.DTOs;

namespace TutorHub.Application.Features.Users.SuspendUser;

public record SuspendUserCommand(
    Guid UserId,
    string Reason
) : IRequest<AdminUserSummaryDto>;
