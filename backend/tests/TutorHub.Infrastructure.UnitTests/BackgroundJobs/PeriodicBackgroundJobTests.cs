using FluentAssertions;
using Microsoft.Extensions.Logging;
using TutorHub.Infrastructure.BackgroundJobs;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.BackgroundJobs;

public class PeriodicBackgroundJobTests
{
    [Fact]
    public async Task ExecuteAsync_SetsJobNameScope_LogsCompletion_AndStopsGracefullyOnCancel()
    {
        var logger = new TestLogger();
        using var cts = new CancellationTokenSource();
        var runs = 0;

        var job = new StubPeriodicJob(logger, TimeSpan.FromMilliseconds(15), null, _ =>
        {
            runs++;
            if (runs >= 2) cts.Cancel();
            return Task.FromResult(runs);
        });

        await job.RunOnceUntilCancelledAsync(cts.Token);

        runs.Should().Be(2);
        logger.Scopes.Should().Contain(s => s.ContainsKey("JobName") && (string?)s["JobName"] == nameof(StubPeriodicJob));
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("has started"));
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("Batch completed") && e.Message.Contains("Processed=2"));
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("is stopping"));
    }

    [Fact]
    public async Task ExecuteAsync_ContinuesAfterFailure_UsesErrorRetryDelay_AndLogsRecovery()
    {
        var logger = new TestLogger();
        using var cts = new CancellationTokenSource();
        var attempt = 0;

        var job = new StubPeriodicJob(
            logger,
            interval: TimeSpan.FromSeconds(30),
            errorRetryDelay: TimeSpan.FromMilliseconds(20),
            handler: _ =>
            {
                attempt++;
                if (attempt == 1) throw new InvalidOperationException("transient db error");
                cts.Cancel();
                return Task.FromResult(3);
            });

        await job.RunOnceUntilCancelledAsync(cts.Token);

        attempt.Should().Be(2);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("Worker loop failed"));
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("Worker loop recovered"));
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("Processed=3"));
    }

    private sealed class StubPeriodicJob(
        ILogger logger,
        TimeSpan interval,
        TimeSpan? errorRetryDelay,
        Func<CancellationToken, Task<int>> handler)
        : PeriodicBackgroundJob(logger, interval, errorRetryDelay)
    {
        protected override Task<int> RunBatchAsync(CancellationToken stoppingToken) => handler(stoppingToken);

        public Task RunOnceUntilCancelledAsync(CancellationToken token) => ExecuteAsync(token);
    }

    private sealed class TestLogger : ILogger
    {
        public List<Dictionary<string, object>> Scopes { get; } = [];
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            if (state is Dictionary<string, object> dict) Scopes.Add(dict);
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
