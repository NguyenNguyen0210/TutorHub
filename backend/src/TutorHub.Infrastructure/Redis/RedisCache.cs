using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Caching;

namespace TutorHub.Infrastructure.Redis;

public sealed class RedisCache : IRedisCache
{
    private readonly IDatabase? _database;
    private readonly string _keyPrefix;
    private readonly ILogger<RedisCache> _logger;

    public RedisCache(
        IConnectionMultiplexer? multiplexer = null,
        IOptions<RedisOptions>? redisOptions = null,
        ILogger<RedisCache>? logger = null)
    {
        _database = multiplexer?.GetDatabase();
        _keyPrefix = redisOptions?.Value.NormalizedInstancePrefix ?? "tutorhub:";
        _logger = logger ?? NullLogger<RedisCache>.Instance;
    }

    private string BuildKey(string key) => $"{_keyPrefix}{key}";

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return default;

        try
        {
            var raw = await _database.StringGetAsync(BuildKey(key));
            if (!raw.HasValue) return default;

            return JsonSerializer.Deserialize<T>((string)raw!);
        }
        catch (Exception ex) when (ex is RedisException or JsonException)
        {
            _logger.LogWarning(ex, "Redis cache read failed for key {CacheKey}; falling back to database.", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return;

        try
        {
            var json = JsonSerializer.Serialize(value);
            await _database.StringSetAsync(BuildKey(key), json, ttl);
        }
        catch (RedisException ex)
        {
            _logger.LogWarning(ex, "Redis cache write failed for key {CacheKey}; continuing without cache.", key);
        }
    }

    public async Task RemoveAsync(params string[] keys)
    {
        if (_database is null || keys.Length == 0) return;

        try
        {
            var redisKeys = keys.Select(k => (RedisKey)BuildKey(k)).ToArray();
            await _database.KeyDeleteAsync(redisKeys);
        }
        catch (RedisException ex)
        {
            _logger.LogWarning(ex, "Redis cache invalidation failed; stale entries will expire by TTL.");
        }
    }
}
