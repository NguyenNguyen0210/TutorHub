using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Infrastructure.Persistence.Concurrency;

public static class PostgresAdvisoryLock
{
    public static bool IsPostgres(IAppDbContext context) =>
        context.Database != null && string.Equals(
            context.Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);

    public static async Task<IDbContextTransaction?> BeginTransactionAsync(
        IAppDbContext context,
        CancellationToken cancellationToken)
    {
        if (context.Database == null || !context.Database.IsRelational())
            return null;

        return await context.Database.BeginTransactionAsync(cancellationToken);
    }

    private static void EnsureActiveTransaction(IAppDbContext context)
    {
        if (context.Database?.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "An active database transaction is required before acquiring PostgreSQL transaction locks.");
        }
    }

    public static Task LockRowAsync(
        IAppDbContext context,
        FormattableString command,
        CancellationToken cancellationToken)
    {
        if (!IsPostgres(context))
        {
            return Task.CompletedTask;
        }

        EnsureActiveTransaction(context);
        return context.Database.ExecuteSqlInterpolatedAsync(command, cancellationToken);
    }

    // Lock the aggregate before loading sibling sessions used to calculate progress.
    // Call only after locking the individual session, matching cancellation lock order.
    public static Task LockEnrollmentForSessionAsync(IAppDbContext context, Guid sessionId, CancellationToken cancellationToken) =>
        LockRowAsync(context, $"SELECT 1 FROM \"Enrollments\" WHERE \"Id\" = (SELECT \"EnrollmentId\" FROM \"Sessions\" WHERE \"Id\" = {sessionId}) FOR UPDATE", cancellationToken);

    public static Task AcquireAsync(
        IAppDbContext context,
        string resource,
        CancellationToken cancellationToken)
    {
        if (!IsPostgres(context))
        {
            return Task.CompletedTask;
        }

        EnsureActiveTransaction(context);
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))",
            cancellationToken);
    }

    public static async Task AcquireManyAsync(
        IAppDbContext context,
        IEnumerable<string> resources,
        CancellationToken cancellationToken)
    {
        foreach (var resource in resources.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            await AcquireAsync(context, resource, cancellationToken);
        }
    }
}
