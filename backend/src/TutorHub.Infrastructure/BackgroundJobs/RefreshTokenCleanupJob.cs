using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;

namespace TutorHub.Infrastructure.BackgroundJobs;

/// <summary>
/// Daily cleanup of long-expired refresh tokens. Keeps tokens past their expiry
/// for <see cref="RetentionPeriod"/> so replay detection on recently rotated
/// tokens continues working while preventing unbounded table growth.
/// </summary>
public class RefreshTokenCleanupJob : BackgroundService
{
    public const int BatchSize = 5_000;
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RefreshTokenCleanupJob> _logger;
    private readonly TimeSpan _checkInterval = TimeSpan.FromHours(24);

    public RefreshTokenCleanupJob(
        IServiceScopeFactory scopeFactory,
        ILogger<RefreshTokenCleanupJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("RefreshTokenCleanupJob has started.");

        using var timer = new PeriodicTimer(_checkInterval);
        try
        {
            do
            {
                try
                {
                    var totalDeleted = await PurgeExpiredTokensAsync(stoppingToken);
                    if (totalDeleted > 0)
                    {
                        _logger.LogInformation("RefreshTokenCleanupJob purged {Count} expired refresh tokens.", totalDeleted);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "An error occurred while cleaning up expired refresh tokens.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }

        _logger.LogInformation("RefreshTokenCleanupJob is stopping.");
    }

    public async Task<int> PurgeExpiredTokensAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var cutoff = clock.UtcNow.Subtract(RetentionPeriod);

        var totalDeleted = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var expiredIds = await context.RefreshTokens
                .AsNoTracking()
                .Where(r => r.ExpiresAt <= cutoff)
                .OrderBy(r => r.ExpiresAt)
                .Select(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            if (expiredIds.Count == 0)
            {
                break;
            }

            var deleted = await context.RefreshTokens
                .Where(r => expiredIds.Contains(r.Id) && r.ExpiresAt <= cutoff)
                .ExecuteDeleteAsync(cancellationToken);

            totalDeleted += deleted;

            if (expiredIds.Count < BatchSize)
            {
                break;
            }
        }

        return totalDeleted;
    }
}
