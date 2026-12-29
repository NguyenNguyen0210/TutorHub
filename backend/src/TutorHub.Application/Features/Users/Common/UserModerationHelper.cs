using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.Common;

/// <summary>
/// Shared target-user loading and last-active-admin validation for actions that disable
/// a user account (<see cref="BanUser.BanUserCommandHandler"/>,
/// <see cref="SuspendUser.SuspendUserCommandHandler"/>, and
/// <see cref="Reports.ResolveReport.ResolveReportCommandHandler"/>).
/// </summary>
internal static class UserModerationHelper
{
    public static async Task<User?> LoadAndValidateTargetForDisableAsync(
        IAppDbContext context,
        Guid targetUserId,
        Guid actingAdminId,
        string actionVerb,
        bool includeTutorApplications,
        CancellationToken cancellationToken)
    {
        if (targetUserId == actingAdminId)
        {
            throw new ConflictException($"Admin cannot {actionVerb} their own account.");
        }

        IQueryable<User> query = includeTutorApplications
            ? context.Users.Include(u => u.TutorApplications)
            : context.Users;

        var user = await query.FirstOrDefaultAsync(u => u.Id == targetUserId, cancellationToken);
        if (user == null)
        {
            return null;
        }

        if (user.Role == UserRole.Admin && user.Status == AccountStatus.Active)
        {
            var activeAdminCount = await context.Users
                .AsNoTracking()
                .CountAsync(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active, cancellationToken);

            if (activeAdminCount <= 1)
            {
                throw new ConflictException($"Cannot {actionVerb} the last active administrator on the platform.");
            }
        }

        return user;
    }
}
