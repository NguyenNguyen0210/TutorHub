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

        // Detect whether the target User was already attached before locking (for example,
        // ResolveReport loads Report.ReportedUser via Include) so we only call ReloadAsync when needed.
        var efContext = context as DbContext;
        var trackedEntry = efContext?.ChangeTracker
            .Entries<User>()
            .FirstOrDefault(e => e.Entity.Id == targetUserId);

        // Non-locking peek to choose lock scope: Admin targets serialize on all Active Admins + target
        // in one deterministic ORDER BY "Id" FOR NO KEY UPDATE query; Student/Tutor targets lock only
        // their own row so regular moderation never blocks on Admins.
        UserRole initialRole;
        if (trackedEntry != null)
        {
            initialRole = trackedEntry.Entity.Role;
        }
        else
        {
            var peekRole = await context.Users
                .AsNoTracking()
                .Where(u => u.Id == targetUserId)
                .Select(u => (UserRole?)u.Role)
                .FirstOrDefaultAsync(cancellationToken);

            if (!peekRole.HasValue)
            {
                return null;
            }

            initialRole = peekRole.Value;
        }

        // Use FOR NO KEY UPDATE rather than FOR UPDATE: we only mutate User.Status (never User.Id),
        // so concurrent disables/reactivations still serialize strictly while FK FOR KEY SHARE checks
        // (e.g., AuditLogs.UserId inserts when another admin moderates a regular Student/Tutor) never block.
        var lockedAdminSet = initialRole == UserRole.Admin;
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

        // Read the fresh post-lock entity once and reuse it for both invariant checks and mutation.
        User? user;
        if (trackedEntry != null)
        {
            if (transactionLock.IsPostgres(context))
            {
                await trackedEntry.ReloadAsync(cancellationToken);
                if (trackedEntry.State == EntityState.Detached)
                {
                    return null;
                }
            }

            if (includeTutorApplications && !trackedEntry.Collection(u => u.TutorApplications).IsLoaded)
            {
                await trackedEntry.Collection(u => u.TutorApplications).LoadAsync(cancellationToken);
            }

            user = trackedEntry.Entity;
        }
        else
        {
            IQueryable<User> query = includeTutorApplications
                ? context.Users.Include(u => u.TutorApplications)
                : context.Users;

            user = await query.FirstOrDefaultAsync(u => u.Id == targetUserId, cancellationToken);
            if (user == null)
            {
                return null;
            }
        }

        if (!lockedAdminSet && user.Role == UserRole.Admin)
        {
            throw new ConflictException("Target user role changed concurrently; please retry.");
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
