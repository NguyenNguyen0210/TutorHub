using TutorHub.Application.Abstractions.Caching;

namespace TutorHub.Application.UnitTests.TestHelpers;

public sealed class NoOpRedisCache : IRedisCache
{
    public static readonly NoOpRedisCache Instance = new();

    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<T?>(default);

    public Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RemoveAsync(params string[] keys) => Task.CompletedTask;
}
