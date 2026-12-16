using System.Data.Common;
using Microsoft.Extensions.Logging;

namespace TutorHub.Infrastructure.BackgroundJobs;

// One instance per sequential worker loop. Item-level errors are logged independently.
internal sealed class JobRunLog(ILogger logger, TimeProvider clock)
{
    private long _started;
    private long _firstFailure;
    private long _lastReport;
    private int _failures;
    private (Type Type, string? State, int MessageHash)? _signature;

    public void Start() => _started = clock.GetTimestamp();

    public void Completed(int count)
    {
        if (_failures > 0)
        {
            logger.LogInformation("Worker loop recovered | Failures={Failures} DurationSeconds={DurationSeconds:0}",
                _failures, clock.GetElapsedTime(_firstFailure).TotalSeconds);
            _failures = 0;
            _signature = null;
        }

        logger.Log(count > 0 ? LogLevel.Information : LogLevel.Debug,
            "Batch completed | Processed={Processed} DurationMs={DurationMs:0.00}",
            count, clock.GetElapsedTime(_started).TotalMilliseconds);
    }

    public void Failed(Exception error, TimeSpan? retryDelay = null)
    {
        var root = error.GetBaseException();
        var signature = (root.GetType(), (root as DbException)?.SqlState, root.Message.GetHashCode(StringComparison.Ordinal));
        var now = clock.GetTimestamp();
        if (_signature != signature)
        {
            _signature = signature;
            _firstFailure = _lastReport = now;
            _failures = 1;
            if (retryDelay is { } delay)
                logger.LogError(error, "Worker loop failed | RetrySeconds={RetrySeconds}", delay.TotalSeconds);
            else
                logger.LogError(error, "Worker loop failed");
            return;
        }

        _failures++;
        if (clock.GetElapsedTime(_lastReport, now) < TimeSpan.FromMinutes(5)) return;
        _lastReport = now;
        logger.LogError("Worker loop still failing | {ExceptionType} Failures={Failures} DurationSeconds={DurationSeconds:0}",
            root.GetType().Name, _failures, clock.GetElapsedTime(_firstFailure, now).TotalSeconds);
    }
}
