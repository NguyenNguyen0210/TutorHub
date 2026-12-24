using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Moq;
using StackExchange.Redis;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.UnitTests.Redis;

public class RedisHealthCheckTests
{
    private readonly Mock<IConnectionMultiplexer> _connection = new();
    private readonly Mock<IDatabase> _database = new();
    private readonly Mock<IServer> _server = new();

    public RedisHealthCheckTests()
    {
        var endpoint = new IPEndPoint(IPAddress.Loopback, 6379);
        _connection.Setup(c => c.GetEndPoints(true)).Returns([endpoint]);
        _connection.Setup(c => c.GetServer(endpoint, It.IsAny<object>())).Returns(_server.Object);
        _connection.Setup(c => c.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(_database.Object);
    }

    private async Task<HealthReportEntry> ProbeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(new ConfigurationBuilder().Build(),
            Mock.Of<IHostEnvironment>(e => e.EnvironmentName == Environments.Development));
        services.AddSingleton(_connection.Object);
        using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<HealthCheckService>();
        var report = await service.CheckHealthAsync(check => check.Name == "redis")
            .WaitAsync(TimeSpan.FromSeconds(10));
        return report.Entries["redis"];
    }

    [Fact]
    public async Task WithoutMultiplexer_ReturnsDegraded()
    {
        var check = new RedisReadinessCheck();
        var result = await check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);
        result.Status.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    public async Task RedisConnectionFailure_ReturnsDegraded()
    {
        _database.Setup(d => d.PingAsync(It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis unavailable"));

        var result = await ProbeAsync();

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Exception.Should().BeOfType<RedisConnectionException>();
    }

    [Fact]
    public async Task UnresponsiveRedis_TimesOutAndReportsDegraded()
    {
        _database.Setup(d => d.PingAsync(It.IsAny<CommandFlags>())).Returns(new TaskCompletionSource<TimeSpan>().Task);

        var result = await ProbeAsync();

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Exception.Should().BeAssignableTo<OperationCanceledException>();
        result.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task HealthyRedis_PingsExistingDatabaseAndServer()
    {
        var result = await ProbeAsync();

        result.Status.Should().Be(HealthStatus.Healthy);
        _database.Verify(d => d.PingAsync(It.IsAny<CommandFlags>()), Times.Once());
        _server.Verify(s => s.PingAsync(It.IsAny<CommandFlags>()), Times.Once());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledToken_ThrowsOperationCanceledException(bool cancelBeforePing)
    {
        _database.Setup(d => d.PingAsync(It.IsAny<CommandFlags>())).Returns(new TaskCompletionSource<TimeSpan>().Task);
        var check = new RedisReadinessCheck(_connection.Object);
        using var cts = new CancellationTokenSource();
        if (cancelBeforePing)
            cts.Cancel();

        var act = async () =>
        {
            var pending = check.CheckHealthAsync(new HealthCheckContext(), cts.Token);
            cts.Cancel();
            await pending;
        };
        await act.Should().ThrowAsync<OperationCanceledException>();
        _database.Verify(d => d.PingAsync(It.IsAny<CommandFlags>()), cancelBeforePing ? Times.Never() : Times.Once());
    }
}
