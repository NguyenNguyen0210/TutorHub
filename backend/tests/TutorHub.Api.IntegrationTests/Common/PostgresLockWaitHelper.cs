using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Deterministic PostgreSQL concurrency test helpers:
/// - Resolves the exact PostgreSQL backend PID of an open DbContext connection.
/// - Verifies via pg_blocking_pids (including queued/indirect waiters via recursive CTE)
///   that competing connections are genuinely blocked by the intended blocker PID rather than
///   counting unrelated lock waiters elsewhere in the database.
/// - Records executed SQL statements via EF Core DbCommandInterceptor.
/// </summary>
internal static class PostgresLockWaitHelper
{
    public static async Task<int> GetBackendPidAsync(DbContext db, CancellationToken cancellationToken = default)
    {
        var pids = await db.Database
            .SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
            .ToListAsync(cancellationToken);
        return pids.Single();
    }

    public static async Task<HashSet<int>> GetBlockedPidsByBlockerAsync(
        DbContext monitorDb,
        int blockerPid,
        CancellationToken cancellationToken = default)
    {
        // Clear PostgreSQL's transaction-cached stats snapshot so connections opened after a
        // barrier transaction began are immediately visible in pg_stat_activity.
        await monitorDb.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()", cancellationToken);

        // Traverse pg_blocking_pids transitively so queued waiters (e.g., C waiting on tuple lock
        // held by B, where B waits on transactionid held by blockerPid) are recognized accurately,
        // while waiters blocked by any unrelated session X are excluded.
        var pids = await monitorDb.Database
            .SqlQuery<int>(
                $"""
                 WITH RECURSIVE blocked_chain AS (
                     SELECT a.pid, 1 AS depth
                     FROM pg_stat_activity a
                     WHERE a.datname = current_database()
                       AND a.pid <> {blockerPid}
                       AND {blockerPid} = ANY(pg_blocking_pids(a.pid))
                     UNION
                     SELECT a.pid, bc.depth + 1
                     FROM pg_stat_activity a
                     JOIN blocked_chain bc ON bc.pid = ANY(pg_blocking_pids(a.pid))
                     WHERE a.datname = current_database()
                       AND a.pid <> {blockerPid}
                       AND bc.depth < 16
                 )
                 SELECT DISTINCT pid AS "Value" FROM blocked_chain
                 """)
            .ToListAsync(cancellationToken);

        return pids.ToHashSet();
    }

    public static async Task WaitForBlockedByAsync(
        DbContext monitorDb,
        int blockerPid,
        int minimumWaiters,
        TimeSpan? timeout = null,
        params Task[] expectedWaitingTasks)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var deadline = DateTime.UtcNow + limit;

        while (DateTime.UtcNow < deadline)
        {
            ThrowIfAnyTaskCompletedEarly(expectedWaitingTasks);

            var blockedPids = await GetBlockedPidsByBlockerAsync(monitorDb, blockerPid);
            if (blockedPids.Count >= minimumWaiters)
            {
                return;
            }

            await Task.Delay(15);
        }

        var actualBlocked = await GetBlockedPidsByBlockerAsync(monitorDb, blockerPid);
        var activity = await DescribeDatabaseActivityAsync(monitorDb);
        throw new TimeoutException(
            $"Timed out after {limit.TotalSeconds:F1}s waiting for {minimumWaiters} waiter(s) blocked by PID {blockerPid}; " +
            $"observed [{string.Join(", ", actualBlocked.OrderBy(p => p))}]. Activity: [{string.Join("; ", activity)}]");
    }

    public static Task WaitForWaitersBlockedByAsync(
        DbContext monitorDb,
        int blockerPid,
        IReadOnlyCollection<int> expectedWaiterPids,
        TimeSpan? timeout = null,
        params Task[] expectedWaitingTasks) =>
        WaitForWaitersBlockedByAsync(
            monitorDb,
            blockerPid,
            () => expectedWaiterPids,
            expectedWaiterPids.Count,
            timeout,
            expectedWaitingTasks);

    public static async Task WaitForWaitersBlockedByAsync(
        DbContext monitorDb,
        int blockerPid,
        Func<IReadOnlyCollection<int>> getWaiterPids,
        int expectedWaiterCount,
        TimeSpan? timeout = null,
        params Task[] expectedWaitingTasks)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var deadline = DateTime.UtcNow + limit;

        while (DateTime.UtcNow < deadline)
        {
            ThrowIfAnyTaskCompletedEarly(expectedWaitingTasks);

            var waiterPids = getWaiterPids()
                .Where(pid => pid > 0 && pid != blockerPid)
                .Distinct()
                .ToList();

            if (waiterPids.Count >= expectedWaiterCount)
            {
                var blockedPids = await GetBlockedPidsByBlockerAsync(monitorDb, blockerPid);
                if (waiterPids.All(blockedPids.Contains))
                {
                    return;
                }
            }

            await Task.Delay(15);
        }

        var finalWaiters = getWaiterPids().Where(pid => pid > 0).Distinct().OrderBy(p => p).ToList();
        var actualBlocked = await GetBlockedPidsByBlockerAsync(monitorDb, blockerPid);
        var activity = await DescribeDatabaseActivityAsync(monitorDb);
        throw new TimeoutException(
            $"Timed out after {limit.TotalSeconds:F1}s waiting for waiter PID(s) [{string.Join(", ", finalWaiters)}] " +
            $"(expected count {expectedWaiterCount}) to be blocked by PID {blockerPid}; " +
            $"blocked by {blockerPid}: [{string.Join(", ", actualBlocked.OrderBy(p => p))}]. " +
            $"Activity: [{string.Join("; ", activity)}]");
    }

    private static void ThrowIfAnyTaskCompletedEarly(Task[] expectedWaitingTasks)
    {
        foreach (var task in expectedWaitingTasks)
        {
            if (task.IsCompleted)
            {
                if (task.IsFaulted)
                {
                    throw new InvalidOperationException(
                        "A competing task faulted before blocking on the PostgreSQL lock.",
                        task.Exception!.GetBaseException());
                }

                throw new InvalidOperationException(
                    "A competing task completed early without waiting on the PostgreSQL lock.");
            }
        }
    }

    private static async Task<List<string>> DescribeDatabaseActivityAsync(DbContext monitorDb)
    {
        await monitorDb.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()");
        return await monitorDb.Database
            .SqlQueryRaw<string>(
                """
                SELECT pid::text || '|' || COALESCE(state, '') || '|' || COALESCE(wait_event_type, '') || '|' || COALESCE(wait_event, '') || '|blockers=' || COALESCE(array_to_string(pg_blocking_pids(pid), ','), '') || '|' || LEFT(COALESCE(query, ''), 120) AS "Value"
                FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid()
                ORDER BY pid
                """)
            .ToListAsync();
    }
}

/// <summary>
/// Captures the live PostgreSQL backend PID whenever EF Core opens an NpgsqlConnection
/// (safe under connection pooling because ProcessID updates on each open).
/// </summary>
internal sealed class BackendPidCaptureInterceptor : DbConnectionInterceptor
{
    private int _currentPid;

    public int CurrentPid => Volatile.Read(ref _currentPid);

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (connection is NpgsqlConnection npgsql && npgsql.ProcessID > 0)
        {
            Volatile.Write(ref _currentPid, npgsql.ProcessID);
        }
    }

    public override Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ConnectionOpened(connection, eventData);
        return Task.CompletedTask;
    }
}

internal sealed class SqlCommandRecorder : DbCommandInterceptor
{
    public ConcurrentQueue<string> Commands { get; } = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Commands.Enqueue(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Commands.Enqueue(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Commands.Enqueue(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// Deterministic barrier right before EF Core sends SaveChangesAsync to PostgreSQL.
/// Guarantees two concurrent optimistic-concurrency requests both read the same pre-update row
/// before either commits its conditional UPDATE.
/// </summary>
internal sealed class SaveChangesGateInterceptor : SaveChangesInterceptor
{
    private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Arrived => _arrived.Task;

    public void Release() => _release.TrySetResult();

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        _arrived.TrySetResult();
        await _release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        return result;
    }
}
