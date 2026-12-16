using Microsoft.EntityFrameworkCore.Storage;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Infrastructure.Persistence.Concurrency;

internal sealed class PostgresTransactionLock : ITransactionLock
{
    public bool IsPostgres(IAppDbContext context) =>
        PostgresAdvisoryLock.IsPostgres(context);

    public Task<IDbContextTransaction?> BeginTransactionAsync(
        IAppDbContext context,
        CancellationToken cancellationToken) =>
        PostgresAdvisoryLock.BeginTransactionAsync(context, cancellationToken);

    public Task LockRowAsync(
        IAppDbContext context,
        FormattableString command,
        CancellationToken cancellationToken) =>
        PostgresAdvisoryLock.LockRowAsync(context, command, cancellationToken);

    public Task LockEnrollmentForSessionAsync(
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        PostgresAdvisoryLock.LockEnrollmentForSessionAsync(context, sessionId, cancellationToken);

    public Task AcquireAsync(
        IAppDbContext context,
        string resource,
        CancellationToken cancellationToken) =>
        PostgresAdvisoryLock.AcquireAsync(context, resource, cancellationToken);

    public Task AcquireManyAsync(
        IAppDbContext context,
        IEnumerable<string> resources,
        CancellationToken cancellationToken) =>
        PostgresAdvisoryLock.AcquireManyAsync(context, resources, cancellationToken);
}
