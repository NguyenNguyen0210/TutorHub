using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Tutors.DTOs;

namespace TutorHub.Infrastructure.Caching;

/// <summary>
/// Public tutor profile cache backed by Microsoft <see cref="HybridCache"/>
/// (L1 in-memory 30s + L2 Redis 15m, built-in stampede protection and serialization).
/// </summary>
public class TutorProfileCacheService : ITutorProfileCacheService
{
    private static readonly HybridCacheEntryOptions EntryOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(15),
        LocalCacheExpiration = TimeSpan.FromSeconds(30)
    };

    private readonly HybridCache _cache;
    private readonly ILogger<TutorProfileCacheService> _logger;

    public TutorProfileCacheService(HybridCache cache, ILogger<TutorProfileCacheService> logger)
    {
        _cache = cache;
        _logger = logger;
    }

    public Task<TutorProfileDto> GetTutorProfileAsync(
        Guid tutorProfileId,
        Func<CancellationToken, Task<TutorProfileDto>> factory,
        CancellationToken cancellationToken = default) =>
        _cache.GetOrCreateAsync(
            CacheKey(tutorProfileId),
            factory,
            static (load, ct) => new ValueTask<TutorProfileDto>(load(ct)),
            EntryOptions,
            tags: null,
            cancellationToken).AsTask();

    public async Task InvalidateTutorProfileAsync(Guid tutorProfileId, CancellationToken cancellationToken = default)
    {
        var key = CacheKey(tutorProfileId);
        try
        {
            await _cache.RemoveAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Tutor profile cache remove failed for {CacheKey}.", key);
        }
    }

    private static string CacheKey(Guid tutorProfileId) => $"tutor:profile:v4:{tutorProfileId:D}";
}
