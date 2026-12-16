using Microsoft.Extensions.Logging;
using TutorHub.Infrastructure.BackgroundJobs;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests;

public class JobRunLogTests
{
    [Fact]
    public void RepeatedFailuresAreSummarizedUntilRecovery()
    {
        var clock = new Clock();
        var logger = new Collector();
        var run = new JobRunLog(logger, clock);
        var error = new InvalidOperationException("first");
        run.Start();
        run.Failed(error);
        run.Failed(error);
        Assert.Single(logger.Events);
        clock.Now += 300;
        run.Failed(error);
        Assert.Contains("Failures=3", logger.Events[1].Text);
        run.Completed(0);
        Assert.Contains("recovered", logger.Events[2].Text);
        Assert.Equal(LogLevel.Debug, logger.Events[3].Level);
        run.Failed(error);
        run.Failed(new InvalidOperationException("different"));
        Assert.Equal(6, logger.Events.Count);
        run.Completed(2);
        Assert.Equal(LogLevel.Information, logger.Events.Last().Level);
    }

    private sealed class Clock : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    private sealed class Collector : ILogger
    {
        public List<(LogLevel Level, string Text)> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Events.Add((level, formatter(state, exception)));
    }
}
