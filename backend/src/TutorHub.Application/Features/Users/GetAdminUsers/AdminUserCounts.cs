using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;
namespace TutorHub.Application.Features.Users.GetAdminUsers;

public record AdminUserCounts(int Total, int Active, int Suspended, int Banned);
