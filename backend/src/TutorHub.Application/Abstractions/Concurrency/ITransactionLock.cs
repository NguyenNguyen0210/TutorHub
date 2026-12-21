using Microsoft.EntityFrameworkCore.Storage;

namespace TutorHub.Application.Abstractions.Concurrency;

/// <summary>
/// Database-agnostic transaction and row-locking contract used by Application handlers.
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

    Task<IReadOnlyList<Guid>> LockRowIdsAsync(
        IAppDbContext context,
        FormattableString query,
        CancellationToken cancellationToken);

    Task LockEnrollmentForSessionAsync(
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken);
}
