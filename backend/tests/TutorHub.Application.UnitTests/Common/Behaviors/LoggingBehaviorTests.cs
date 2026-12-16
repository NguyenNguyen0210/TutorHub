using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Common.Behaviors;

namespace TutorHub.Application.UnitTests.Common.Behaviors;

public class LoggingBehaviorTests
{
    private sealed record SensitiveCommand(string Email, string Password, string RefreshToken);

    [Fact]
    public async Task Handle_SetsUseCaseScope_LogsDebug_AndNeverLogsSensitivePayload()
    {
        var logger = new RecordingLogger<LoggingBehavior<SensitiveCommand, string>>();
        var behavior = new LoggingBehavior<SensitiveCommand, string>(logger);
        var command = new SensitiveCommand("alice@test.local", "SuperSecretPassword!123", "rt_secret_token_999");

        var result = await behavior.Handle(command, () => Task.FromResult("ok"), CancellationToken.None);

        result.Should().Be("ok");
        logger.Scopes.Should().ContainSingle(scope =>
            scope.ContainsKey("UseCase") && Equals(scope["UseCase"], nameof(SensitiveCommand)));

        logger.Entries.Should().HaveCount(2);
        logger.Entries.Should().OnlyContain(entry => entry.Level == LogLevel.Debug);
        logger.Entries.Should().NotContain(entry =>
            entry.Message.Contains("SuperSecretPassword!123", StringComparison.Ordinal) ||
            entry.Message.Contains("rt_secret_token_999", StringComparison.Ordinal) ||
            entry.Message.Contains("alice@test.local", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Handle_WhenNextThrows_PropagatesExceptionWithoutLoggingError()
    {
        var logger = new RecordingLogger<LoggingBehavior<SensitiveCommand, string>>();
        var behavior = new LoggingBehavior<SensitiveCommand, string>(logger);
        var command = new SensitiveCommand("alice@test.local", "SuperSecretPassword!123", "rt_secret_token_999");

        var act = async () => await behavior.Handle(
            command,
            () => throw new InvalidOperationException("Boom"),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Boom");
        logger.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Error);
        logger.Entries.Should().NotContain(entry => entry.Exception != null);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];
        public List<IReadOnlyDictionary<string, object>> Scopes { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            if (state is IReadOnlyDictionary<string, object> dict)
            {
                Scopes.Add(dict);
            }

            return NoOpDisposable.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception), exception));
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public static readonly NoOpDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
