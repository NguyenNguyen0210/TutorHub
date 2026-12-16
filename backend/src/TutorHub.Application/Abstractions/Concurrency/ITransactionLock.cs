using Microsoft.EntityFrameworkCore.Storage;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Application.Abstractions.Concurrency;

/// <summary>
/// Database-agnostic transaction and advisory locking contract used by Application handlers.
/// </summary>
public interface ITransactionLock
{
    bool IsPostgres(IAppDbContext context);

    Task<IDbContextTransaction?> BeginTransactionAsync(
        IAppDbContext context,
        CancellationToken cancellationToken);

    Task LockRowAsync(
        IAppDbContext context,
        FormattableString command,
        CancellationToken cancellationToken);

    Task LockEnrollmentForSessionAsync(
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken);

    Task AcquireAsync(
        IAppDbContext context,
        string resource,
        CancellationToken cancellationToken);

    Task AcquireManyAsync(
        IAppDbContext context,
        IEnumerable<string> resources,
        CancellationToken cancellationToken);
}
