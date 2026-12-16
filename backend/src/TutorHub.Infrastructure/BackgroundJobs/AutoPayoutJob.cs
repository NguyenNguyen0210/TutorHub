using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Features.Sessions.Payouts;

namespace TutorHub.Infrastructure.BackgroundJobs;

public class AutoPayoutJob : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AutoPayoutJob> _logger;

    public AutoPayoutJob(
        IServiceScopeFactory scopeFactory,
        ILogger<AutoPayoutJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AutoPayoutJob started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessAutoPayoutAsync(stoppingToken);
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing AutoPayoutJob loop");
                await Task.Delay(ErrorRetryDelay, stoppingToken);
            }
        }

        _logger.LogInformation("AutoPayoutJob stopped");
    }

    public async Task<int> ProcessAutoPayoutAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var payoutService = scope.ServiceProvider.GetRequiredService<ISessionPayoutService>();
        return await payoutService.ProcessDueSessionsAsync(cancellationToken);
    }
}
