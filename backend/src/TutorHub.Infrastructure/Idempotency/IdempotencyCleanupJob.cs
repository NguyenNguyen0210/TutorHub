using TutorHub.Infrastructure.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Idempotency;

public class IdempotencyCleanupJob : BackgroundService
{
    public const int BatchSize = 5_000;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<IdempotencyCleanupJob> _logger;
    private readonly TimeSpan _checkInterval = TimeSpan.FromHours(1);

    public IdempotencyCleanupJob(
        IServiceScopeFactory scopeFactory,
        ILogger<IdempotencyCleanupJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var run = new JobRunLog(_logger, TimeProvider.System);
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["JobName"] = GetType().Name });
        _logger.LogInformation("IdempotencyCleanupJob has started.");

        using var timer = new PeriodicTimer(_checkInterval);
        try
        {
            do
            {
                try
                {
                    run.Start();
                    var totalProcessed = await PurgeExpiredRecordsAsync(stoppingToken);
                    run.Completed(totalProcessed);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    run.Failed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }

        _logger.LogInformation("IdempotencyCleanupJob is stopping.");
    }

    public async Task<int> PurgeExpiredRecordsAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var now = clock.UtcNow;

        var totalProcessed = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            // Keep the small receipt for reconciliation after replay expires.
            // Legacy records have no receipt and retain their original cleanup policy.
            var expiredIds = await context.IdempotencyRecords
                .AsNoTracking()
                .Where(r => r.Status == IdempotencyRecordStatus.Completed && r.ExpiresAt <= now
                    && (r.ResultId == null || r.ResponseBody != null))
                .OrderBy(r => r.ExpiresAt)
                .Select(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            if (expiredIds.Count == 0)
            {
                break;
            }

            var expired = context.IdempotencyRecords
                .Where(r => expiredIds.Contains(r.Id) && r.Status == IdempotencyRecordStatus.Completed);
            totalProcessed += await expired.Where(r => r.ResultId != null)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ResponseBody, (string?)null), cancellationToken);

            totalProcessed += await expired.Where(r => r.ResultId == null)
                .ExecuteDeleteAsync(cancellationToken);

            if (expiredIds.Count < BatchSize)
            {
                break;
            }
        }

        return totalProcessed;
    }
}
