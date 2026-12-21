using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Deterministic PostgreSQL concurrency test helpers:
/// - Queries pg_stat_activity to verify competing connections are genuinely blocked on a DB lock
///   before releasing a barrier or advancing a test clock.
/// - Records executed SQL statements via EF Core DbCommandInterceptor to verify lock elimination.
/// </summary>
internal static class PostgresLockWaitHelper
{
    public static async Task WaitForLockWaitersAsync(
        DbContext db,
        int minimumWaiters,
        TimeSpan? timeout = null,
        params Task[] expectedWaitingTasks)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var deadline = DateTime.UtcNow + limit;

        while (DateTime.UtcNow < deadline)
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

            var waiting = await CountActiveLockWaitersAsync(db);
            if (waiting >= minimumWaiters)
            {
                return;
            }

            await Task.Delay(15);
        }

        var actual = await CountActiveLockWaitersAsync(db);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()");
        var activity = await db.Database
            .SqlQueryRaw<string>(
                """
                SELECT COALESCE(state, '') || '|' || COALESCE(wait_event_type, '') || '|' || COALESCE(wait_event, '') || '|' || LEFT(COALESCE(query, ''), 120) AS "Value"
                FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid()
                """)
            .ToListAsync();
        throw new TimeoutException(
            $"Timed out after {limit.TotalSeconds:F1}s waiting for {minimumWaiters} PostgreSQL lock waiter(s); observed {actual}. Activity: [{string.Join("; ", activity)}]");
    }

    public static async Task<int> CountActiveLockWaitersAsync(DbContext db)
    {
        // Clear PostgreSQL's transaction-cached stats snapshot so connections opened after the
        // barrier transaction began are immediately visible in pg_stat_activity.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()");

        // Query pg_locks joined to pg_stat_activity (NOT granted) rather than filtering state = 'active':
        // under Npgsql's extended query protocol, a backend waiting on a PostgreSQL transactionid/tuple
        // lock can report state = 'idle' from the prior pooled command, and transactionid locks have
        // database IS NULL in pg_locks.
        var counts = await db.Database
            .SqlQueryRaw<int>(
                """
                SELECT COUNT(DISTINCT l.pid)::int AS "Value"
                FROM pg_locks l
                JOIN pg_stat_activity a ON a.pid = l.pid
                WHERE a.datname = current_database()
                  AND l.pid <> pg_backend_pid()
                  AND NOT l.granted
                """)
            .ToListAsync();

        return counts.Single();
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
