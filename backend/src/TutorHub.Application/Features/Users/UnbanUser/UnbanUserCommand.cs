using MediatR;
using TutorHub.Application.Features.Users.DTOs;

namespace TutorHub.Application.Features.Users.UnbanUser;

public record UnbanUserCommand(
    Guid UserId,
    string Reason
) : IRequest<AdminUserSummaryDto>;
