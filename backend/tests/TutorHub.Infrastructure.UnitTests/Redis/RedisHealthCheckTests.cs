using FluentAssertions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Moq;
using StackExchange.Redis;
using TutorHub.Infrastructure.HealthChecks;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.UnitTests.Redis;

/// <summary>
/// Redis is a required readiness dependency.
/// </summary>
public class RedisHealthCheckTests
{
    [Fact]
    public async Task WithoutMultiplexer_ReturnsUnhealthy()
    {
        var check = new RedisHealthCheck();

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        result.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task RedisConnectionFailure_ReturnsUnhealthy()
    {
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
            .Throws(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis unavailable"));
        var check = new RedisHealthCheck(multiplexer.Object);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        result.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task HealthyPing_ReturnsHealthyWithLatency()
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.PingAsync(It.IsAny<CommandFlags>())).ReturnsAsync(TimeSpan.FromMilliseconds(3.2));
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);
        var check = new RedisHealthCheck(multiplexer.Object);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        result.Status.Should().Be(HealthStatus.Healthy);
        result.Description.Should().Contain("Redis ping took");
    }

    [Fact]
    public async Task CancelledToken_ThrowsOperationCanceledException()
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.PingAsync(It.IsAny<CommandFlags>())).Returns(new TaskCompletionSource<TimeSpan>().Task);
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);
        var check = new RedisHealthCheck(multiplexer.Object);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => check.CheckHealthAsync(new HealthCheckContext(), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
