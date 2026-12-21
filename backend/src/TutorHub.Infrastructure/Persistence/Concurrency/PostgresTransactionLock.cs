using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Infrastructure.Persistence.Concurrency;

internal sealed class PostgresTransactionLock : ITransactionLock
{
    public bool IsPostgres(IAppDbContext context) =>
        context.Database != null && string.Equals(
            context.Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);

    public async Task<IDbContextTransaction?> BeginTransactionAsync(
        IAppDbContext context,
        CancellationToken cancellationToken)
    {
        if (context.Database == null || !context.Database.IsRelational())
        {
            return null;
        }

        return await context.Database.BeginTransactionAsync(cancellationToken);
    }

    public Task LockRowAsync(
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

    public async Task<IReadOnlyList<Guid>> LockRowIdsAsync(
        IAppDbContext context,
        FormattableString query,
        CancellationToken cancellationToken)
    {
        if (!IsPostgres(context))
        {
            return Array.Empty<Guid>();
        }

        EnsureActiveTransaction(context);
        return await context.Database
            .SqlQuery<Guid>(query)
            .ToListAsync(cancellationToken);
    }

    // Lock the aggregate before loading sibling sessions used to calculate progress.
    // Call only after locking the individual session, matching cancellation lock order.
    public Task LockEnrollmentForSessionAsync(
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        LockRowAsync(
            context,
            $"SELECT 1 FROM \"Enrollments\" WHERE \"Id\" = (SELECT \"EnrollmentId\" FROM \"Sessions\" WHERE \"Id\" = {sessionId}) FOR UPDATE",
            cancellationToken);

    private static void EnsureActiveTransaction(IAppDbContext context)
    {
        if (context.Database?.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "An active database transaction is required before acquiring PostgreSQL transaction locks.");
        }
    }
}
