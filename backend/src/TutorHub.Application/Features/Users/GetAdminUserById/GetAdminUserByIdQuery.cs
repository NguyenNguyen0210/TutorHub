using MediatR;
using TutorHub.Application.Features.Users.DTOs;

namespace TutorHub.Application.Features.Users.GetAdminUserById;

public record GetAdminUserByIdQuery(
    Guid UserId
) : IRequest<AdminUserDetailDto>;
