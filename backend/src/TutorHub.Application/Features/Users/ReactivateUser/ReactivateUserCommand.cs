using MediatR;
using TutorHub.Application.Features.Users.DTOs;

namespace TutorHub.Application.Features.Users.ReactivateUser;

public record ReactivateUserCommand(
    Guid UserId
) : IRequest<AdminUserSummaryDto>;
