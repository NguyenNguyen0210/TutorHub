using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.Common;

/// <summary>
/// Shared PostgreSQL row-locking and last-active-admin protection for actions that can disable
/// a user account (<see cref="BanUser.BanUserCommandHandler"/>,
/// <see cref="SuspendUser.SuspendUserCommandHandler"/>, and
/// <see cref="Reports.ResolveReport.ResolveReportCommandHandler"/>).
/// </summary>
internal static class UserModerationLockHelper
{
    public static async Task<User?> LockAndValidateTargetForDisableAsync(
        IAppDbContext context,
        ITransactionLock transactionLock,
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

        // Non-locking peek to choose lock scope: Admin targets serialize on all Active Admins + target
        // in one deterministic ORDER BY "Id" FOR UPDATE query (preventing target-then-set deadlocks);
        // Student/Tutor targets lock only their own row so regular moderation never blocks on Admins.
        var initialRole = await context.Users
            .AsNoTracking()
            .Where(u => u.Id == targetUserId)
            .Select(u => (UserRole?)u.Role)
            .FirstOrDefaultAsync(cancellationToken);

        if (!initialRole.HasValue)
        {
            return null;
        }

        // Use FOR NO KEY UPDATE rather than FOR UPDATE: we only mutate User.Status (never User.Id),
        // so concurrent disables/reactivations still serialize strictly while FK FOR KEY SHARE checks
        // (e.g., AuditLogs.UserId inserts when another admin moderates a regular Student/Tutor) never block.
        var lockedAdminSet = initialRole.Value == UserRole.Admin;
        if (lockedAdminSet)
        {
            await transactionLock.LockRowAsync(
                context,
                $"SELECT 1 FROM \"Users\" WHERE (\"Role\" = 'Admin' AND \"Status\" = 'Active') OR \"Id\" = {targetUserId} ORDER BY \"Id\" FOR NO KEY UPDATE",
                cancellationToken);
        }
        else
        {
            await transactionLock.LockRowAsync(
                context,
                $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {targetUserId} ORDER BY \"Id\" FOR NO KEY UPDATE",
                cancellationToken);
        }

        // Fresh post-lock read bypassing EF ChangeTracker so pre-loaded Include graphs cannot hide updates.
        var freshSnapshot = await context.Users
            .AsNoTracking()
            .Where(u => u.Id == targetUserId)
            .Select(u => new { u.Role, u.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (freshSnapshot == null)
        {
            return null;
        }

        if (!lockedAdminSet && freshSnapshot.Role == UserRole.Admin)
        {
            throw new ConflictException("Target user role changed concurrently; please retry.");
        }

        if (freshSnapshot.Role == UserRole.Admin && freshSnapshot.Status == AccountStatus.Active)
        {
            var activeAdminCount = await context.Users
                .AsNoTracking()
                .CountAsync(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active, cancellationToken);

            if (activeAdminCount <= 1)
            {
                throw new ConflictException($"Cannot {actionVerb} the last active administrator on the platform.");
            }
        }

        IQueryable<User> query = includeTutorApplications
            ? context.Users.Include(u => u.TutorApplications)
            : context.Users;

        var user = await query.FirstOrDefaultAsync(u => u.Id == targetUserId, cancellationToken);
        if (user == null)
        {
            return null;
        }

        // Refresh tracked entity if it was already attached before locking (e.g., Report.ReportedUser via Include).
        if (transactionLock.IsPostgres(context) && context is DbContext efContext)
        {
            await efContext.Entry(user).ReloadAsync(cancellationToken);
        }

        return user;
    }
}
