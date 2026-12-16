using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using TutorHub.Api.Exceptions;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class GlobalExceptionClassificationTests
{
    [Fact]
    public async Task InfrastructureInvalidOperation_IsServerError_AndLogsAtErrorWithException()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        await handler.TryHandleAsync(context, new InvalidOperationException("Internal conversion failure"), CancellationToken.None);

        context.Response.StatusCode.Should().Be(500);
        Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()).Should().NotContain("Internal conversion failure");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task DomainStateGuard_RemainsConflict_AndLogsAtWarningWithoutException()
    {
        var user = new User { Status = AccountStatus.Banned };
        var exception = Assert.Throws<InvalidOperationException>(() => user.Reactivate());
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        context.Response.StatusCode.Should().Be(409);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
    }

    [Fact]
    public async Task BadRequestAppException_LogsAtWarningWithoutException()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        await handler.TryHandleAsync(context, new BadRequestException("Invalid booking request"), CancellationToken.None);

        context.Response.StatusCode.Should().Be(400);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
    }

    [Fact]
    public async Task InfrastructureArgumentNullException_IsServerError_AndDoesNotLeakParamName()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        var exception = Assert.Throws<ArgumentNullException>(() => ArgumentNullException.ThrowIfNull((string?)null, "connectionString"));

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        context.Response.StatusCode.Should().Be(500);
        Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()).Should().NotContain("connectionString");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception is ArgumentNullException);
    }

    [Fact]
    public async Task DomainArgumentException_RemainsBadRequest_AndLogsAtWarning()
    {
        var exception = Assert.Throws<ArgumentException>(() => LearningRecord.Create(Guid.NewGuid(), Guid.NewGuid(), "   "));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        context.Response.StatusCode.Should().Be(400);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, exception, formatter(state, exception)));
        }
    }
}
