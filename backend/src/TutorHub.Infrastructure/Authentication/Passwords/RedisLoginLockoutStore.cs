using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Authentication.Passwords;

public sealed class RedisLoginLockoutStore : ILoginLockoutStore
{
    private readonly IDatabase? _database;
    private readonly IClock _clock;
    private readonly string _keyPrefix;
    private readonly ILogger<RedisLoginLockoutStore> _logger;

    public RedisLoginLockoutStore(
        IClock clock,
        IConnectionMultiplexer? multiplexer = null,
        IOptions<RedisOptions>? redisOptions = null,
        ILogger<RedisLoginLockoutStore>? logger = null)
    {
        _clock = clock;
        _database = multiplexer?.GetDatabase();
        _keyPrefix = redisOptions?.Value.NormalizedInstancePrefix ?? "tutorhub:";
        _logger = logger ?? NullLogger<RedisLoginLockoutStore>.Instance;
    }

    private string FailsKey(Guid userId) => $"{_keyPrefix}auth:lockout:fails:{userId:D}";
    private string UntilKey(Guid userId) => $"{_keyPrefix}auth:lockout:until:{userId:D}";

    public async Task<LoginLockoutState> GetStateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return LoginLockoutState.None;

        try
        {
            var values = await _database.StringGetAsync([FailsKey(userId), UntilKey(userId)]);
            var nowMs = new DateTimeOffset(_clock.UtcNow).ToUnixTimeMilliseconds();

            if (values[1].TryParse(out long untilMs) && untilMs > nowMs)
            {
                return new LoginLockoutState(0, DateTimeOffset.FromUnixTimeMilliseconds(untilMs).UtcDateTime);
            }

            var fails = values[0].TryParse(out long rawFails) && rawFails > 0 ? (int)rawFails : 0;
            return new LoginLockoutState(fails, null);
        }
        catch (RedisException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable while reading login lockout state; failing open.");
            return LoginLockoutState.None;
        }
    }

    public async Task<LoginLockoutState> RecordFailureAsync(
        Guid userId,
        int maxFailedAttempts,
        TimeSpan lockoutDuration,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxFailedAttempts <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFailedAttempts), "Threshold must be positive.");
        if (lockoutDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockoutDuration), "Lockout duration must be positive.");
        if (_database is null) return LoginLockoutState.None;

        var failsKey = FailsKey(userId);
        var untilKey = UntilKey(userId);
        var now = _clock.UtcNow;
        var nowMs = new DateTimeOffset(now).ToUnixTimeMilliseconds();

        try
        {
            var existingUntil = await _database.StringGetAsync(untilKey);
            if (existingUntil.TryParse(out long lockedUntilMs) && lockedUntilMs > nowMs)
            {
                return new LoginLockoutState(0, DateTimeOffset.FromUnixTimeMilliseconds(lockedUntilMs).UtcDateTime);
            }

            var fails = await _database.StringIncrementAsync(failsKey);
            if (fails == 1)
            {
                await _database.KeyExpireAsync(failsKey, lockoutDuration);
            }

            if (fails >= maxFailedAttempts)
            {
                var lockUntil = now.Add(lockoutDuration);
                var lockUntilMs = new DateTimeOffset(lockUntil).ToUnixTimeMilliseconds();
                await _database.StringSetAsync(untilKey, lockUntilMs, lockoutDuration, When.NotExists);
                await _database.KeyDeleteAsync(failsKey);
                return new LoginLockoutState(0, lockUntil);
            }

            return new LoginLockoutState((int)fails, null);
        }
        catch (RedisException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable while recording failed login attempt; failing open.");
            return LoginLockoutState.None;
        }
    }

    public async Task ResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return;

        try
        {
            await _database.KeyDeleteAsync([FailsKey(userId), UntilKey(userId)]);
        }
        catch (RedisException ex)
        {
            _logger.LogWarning(ex, "Redis unavailable while resetting login lockout state; failing open.");
        }
    }
}
