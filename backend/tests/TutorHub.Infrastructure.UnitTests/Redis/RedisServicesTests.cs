using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Infrastructure.Authentication.Passwords;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.UnitTests.Redis;

public class RedisServicesTests
{
    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow => utcNow;
    }

    [Fact]
    public async Task RedisLoginLockoutStore_WhenRedisUnavailable_FailsOpenWithoutThrowing()
    {
        var dbMock = new Mock<IDatabase>();
        dbMock.Setup(d => d.StringGetAsync(It.IsAny<RedisKey[]>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        dbMock.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        dbMock.Setup(d => d.KeyDeleteAsync(It.IsAny<RedisKey[]>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));

        var muxMock = new Mock<IConnectionMultiplexer>();
        muxMock.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object?>())).Returns(dbMock.Object);

        var store = new RedisLoginLockoutStore(
            new FixedClock(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc)),
            muxMock.Object,
            Options.Create(new RedisOptions { InstanceName = "test:" }));

        var userId = Guid.NewGuid();
        (await store.GetStateAsync(userId)).Should().Be(LoginLockoutState.None);
        (await store.RecordFailureAsync(userId, 5, TimeSpan.FromMinutes(15))).Should().Be(LoginLockoutState.None);
        await store.ResetAsync(userId);
    }

    [Fact]
    public async Task RedisLoginLockoutStore_ValidatesThresholdAndDuration()
    {
        var store = new RedisLoginLockoutStore(new FixedClock(DateTime.UtcNow));

        var badThreshold = () => store.RecordFailureAsync(Guid.NewGuid(), 0, TimeSpan.FromMinutes(15));
        await badThreshold.Should().ThrowAsync<ArgumentOutOfRangeException>();

        var badDuration = () => store.RecordFailureAsync(Guid.NewGuid(), 5, TimeSpan.Zero);
        await badDuration.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task RedisCache_ReturnsCachedValue_AndFailsOpenOnCorruptJsonOrRedisError()
    {
        var dbMock = new Mock<IDatabase>();
        dbMock.Setup(d => d.StringGetAsync((RedisKey)"test:ok", It.IsAny<CommandFlags>()))
            .ReturnsAsync("""["Math","Physics"]""");
        dbMock.Setup(d => d.StringGetAsync((RedisKey)"test:corrupt", It.IsAny<CommandFlags>()))
            .ReturnsAsync("{not-json");
        dbMock.Setup(d => d.StringGetAsync((RedisKey)"test:down", It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        dbMock.Setup(d => d.KeyDeleteAsync(It.IsAny<RedisKey[]>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));

        var muxMock = new Mock<IConnectionMultiplexer>();
        muxMock.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object?>())).Returns(dbMock.Object);

        var cache = new RedisCache(muxMock.Object, Options.Create(new RedisOptions { InstanceName = "test:" }));

        var hit = await cache.GetAsync<List<string>>("ok");
        hit.Should().Equal("Math", "Physics");

        (await cache.GetAsync<List<string>>("corrupt")).Should().BeNull();
        (await cache.GetAsync<List<string>>("down")).Should().BeNull();
        await cache.RemoveAsync("ok", "down");
    }
}
