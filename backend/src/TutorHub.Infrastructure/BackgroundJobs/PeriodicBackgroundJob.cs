using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TutorHub.Infrastructure.BackgroundJobs;

public abstract class PeriodicBackgroundJob(
    ILogger logger,
    TimeSpan interval,
    TimeSpan? errorRetryDelay = null,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    protected abstract Task<int> RunBatchAsync(CancellationToken stoppingToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var jobName = GetType().Name;
        var run = new JobRunLog(logger, _timeProvider);
        using var logScope = logger.BeginScope(new Dictionary<string, object> { ["JobName"] = jobName });
        logger.LogInformation("{JobName} has started.", jobName);

        using var timer = errorRetryDelay is null ? new PeriodicTimer(interval, _timeProvider) : null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var failed = false;
                try
                {
                    run.Start();
                    var processed = await RunBatchAsync(stoppingToken);
                    run.Completed(processed);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    failed = true;
                    run.Failed(ex, errorRetryDelay);
                }

                if (timer is not null)
                {
                    if (!await timer.WaitForNextTickAsync(stoppingToken))
                        break;
                }
                else
                {
                    await Task.Delay(failed ? errorRetryDelay!.Value : interval, _timeProvider, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }

        logger.LogInformation("{JobName} is stopping.", jobName);
    }
}
