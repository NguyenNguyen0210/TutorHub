using TutorHub.Application.Abstractions.Concurrency;

namespace TutorHub.Application.Features.Sessions.Scheduling;

/// <summary>
/// Enforces a single deterministic PostgreSQL row-lock ordering shared by
/// <see cref="ScheduleSession.ScheduleSessionCommandHandler"/> and
/// <see cref="ScheduleSessionsBatch.ScheduleSessionsBatchHandler"/>:
/// 1. Target <c>Sessions</c> (<c>ORDER BY "Id" FOR UPDATE</c>)
/// 2. Distinct <c>StudentProfiles</c> (<c>ORDER BY "Id" FOR UPDATE</c>)
/// 3. Distinct <c>TutorProfiles</c> (<c>ORDER BY "Id" FOR UPDATE</c>)
/// </summary>
internal static class SessionSchedulingLockHelper
{
    public static async Task LockSessionsAsync(
        IAppDbContext context,
        ITransactionLock transactionLock,
        IEnumerable<Guid> sessionIds,
        CancellationToken cancellationToken)
    {
        var sortedIds = sessionIds.Distinct().OrderBy(id => id).ToArray();
        if (sortedIds.Length == 0)
        {
            return;
        }

        var lockedIds = await transactionLock.LockRowIdsAsync(
            context,
            $"SELECT \"Id\" AS \"Value\" FROM \"Sessions\" WHERE \"Id\" = ANY({sortedIds}) ORDER BY \"Id\" FOR UPDATE",
            cancellationToken);

        if (transactionLock.IsPostgres(context) && lockedIds.Count != sortedIds.Length)
        {
            var missingId = sortedIds.First(id => !lockedIds.Contains(id));
            throw new NotFoundException("Session", missingId);
        }
    }

    public static async Task LockProfilesAsync(
        IAppDbContext context,
        ITransactionLock transactionLock,
        IEnumerable<Guid> studentProfileIds,
        IEnumerable<Guid> tutorProfileIds,
        CancellationToken cancellationToken)
    {
        var sortedStudentIds = studentProfileIds.Distinct().OrderBy(id => id).ToArray();
        if (sortedStudentIds.Length > 0)
        {
            var lockedStudentIds = await transactionLock.LockRowIdsAsync(
                context,
                $"SELECT \"Id\" AS \"Value\" FROM \"StudentProfiles\" WHERE \"Id\" = ANY({sortedStudentIds}) ORDER BY \"Id\" FOR UPDATE",
                cancellationToken);

            if (transactionLock.IsPostgres(context) && lockedStudentIds.Count != sortedStudentIds.Length)
            {
                var missingId = sortedStudentIds.First(id => !lockedStudentIds.Contains(id));
                throw new NotFoundException("StudentProfile", missingId);
            }
        }

        var sortedTutorIds = tutorProfileIds.Distinct().OrderBy(id => id).ToArray();
        if (sortedTutorIds.Length > 0)
        {
            var lockedTutorIds = await transactionLock.LockRowIdsAsync(
                context,
                $"SELECT \"Id\" AS \"Value\" FROM \"TutorProfiles\" WHERE \"Id\" = ANY({sortedTutorIds}) ORDER BY \"Id\" FOR UPDATE",
                cancellationToken);

            if (transactionLock.IsPostgres(context) && lockedTutorIds.Count != sortedTutorIds.Length)
            {
                var missingId = sortedTutorIds.First(id => !lockedTutorIds.Contains(id));
                throw new NotFoundException("TutorProfile", missingId);
            }
        }
    }
}
