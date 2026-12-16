using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Infrastructure.Caching;

/// <summary>
/// Public service detail cache backed by Microsoft <see cref="HybridCache"/>
/// (L1 in-memory 30s + L2 Redis 10m, built-in stampede protection and serialization).
/// </summary>
public class ServiceDetailCacheService : IServiceDetailCacheService
{
    private static readonly HybridCacheEntryOptions EntryOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(10),
        LocalCacheExpiration = TimeSpan.FromSeconds(30)
    };

    private readonly HybridCache _cache;
    private readonly ILogger<ServiceDetailCacheService> _logger;

    public ServiceDetailCacheService(HybridCache cache, ILogger<ServiceDetailCacheService> logger)
    {
        _cache = cache;
        _logger = logger;
    }

    public Task<ServiceDetailDto> GetServiceDetailAsync(
        Guid serviceId,
        Func<CancellationToken, Task<ServiceDetailDto>> factory,
        CancellationToken cancellationToken = default) =>
        _cache.GetOrCreateAsync(
            CacheKey(serviceId),
            factory,
            static (load, ct) => new ValueTask<ServiceDetailDto>(load(ct)),
            EntryOptions,
            tags: null,
            cancellationToken).AsTask();

    public async Task InvalidateServiceDetailAsync(Guid serviceId, CancellationToken cancellationToken = default)
    {
        var key = CacheKey(serviceId);
        try
        {
            await _cache.RemoveAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Service detail cache remove failed for {CacheKey}.", key);
        }
    }

    private static string CacheKey(Guid serviceId) => $"service:detail:v5:{serviceId:D}";
}
