using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Features.Sessions.Payouts;

namespace TutorHub.Infrastructure.BackgroundJobs;

public class AutoPayoutJob : PeriodicBackgroundJob
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;

    public AutoPayoutJob(
        IServiceScopeFactory scopeFactory,
        ILogger<AutoPayoutJob> logger)
        : base(logger, PollInterval, ErrorRetryDelay)
    {
        _scopeFactory = scopeFactory;
    }

    protected override Task<int> RunBatchAsync(CancellationToken stoppingToken) =>
        ProcessAutoPayoutAsync(stoppingToken);

    public async Task<int> ProcessAutoPayoutAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var payoutService = scope.ServiceProvider.GetRequiredService<ISessionPayoutService>();
        return await payoutService.ProcessDueSessionsAsync(cancellationToken);
    }
}
