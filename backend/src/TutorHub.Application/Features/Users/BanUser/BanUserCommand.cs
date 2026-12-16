using MediatR;
using TutorHub.Application.Features.Users.DTOs;

namespace TutorHub.Application.Features.Users.BanUser;

public record BanUserCommand(
    Guid UserId,
    string Reason
) : IRequest<AdminUserSummaryDto>;
