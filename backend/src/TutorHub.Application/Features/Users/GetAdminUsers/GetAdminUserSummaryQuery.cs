using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;
namespace TutorHub.Application.Features.Users.GetAdminUsers;

public record GetAdminUserSummaryQuery : IRequest<AdminUserCounts>;
