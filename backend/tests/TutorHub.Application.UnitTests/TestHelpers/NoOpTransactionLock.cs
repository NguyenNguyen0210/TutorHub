using Microsoft.EntityFrameworkCore.Storage;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Application.UnitTests.TestHelpers;

internal sealed class NoOpTransactionLock : ITransactionLock
{
    public static readonly NoOpTransactionLock Instance = new();

    private NoOpTransactionLock()
    {
    }

    public bool IsPostgres(IAppDbContext context) => false;

    public Task<IDbContextTransaction?> BeginTransactionAsync(
        IAppDbContext context,
        CancellationToken cancellationToken) =>
        Task.FromResult<IDbContextTransaction?>(null);

    public Task LockRowAsync(
        IAppDbContext context,
        FormattableString command,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task LockEnrollmentForSessionAsync(
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireAsync(
        IAppDbContext context,
        string resource,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireManyAsync(
        IAppDbContext context,
        IEnumerable<string> resources,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
