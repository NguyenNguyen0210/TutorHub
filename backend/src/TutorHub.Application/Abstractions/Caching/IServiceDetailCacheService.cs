using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Abstractions.Caching;

/// <summary>
/// Read-through cache for public service detail views.
/// The factory receives the cache's own CancellationToken so stampede waiters
/// are not aborted when only the first caller cancels.
/// </summary>
public interface IServiceDetailCacheService
{
    Task<ServiceDetailDto> GetServiceDetailAsync(
        Guid serviceId,
        Func<CancellationToken, Task<ServiceDetailDto>> factory,
        CancellationToken cancellationToken = default);

    /// <summary>Drops the cached service detail entry.</summary>
    Task InvalidateServiceDetailAsync(Guid serviceId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pass-through used in unit tests when caching is omitted.
/// </summary>
public sealed class NoOpServiceDetailCacheService : IServiceDetailCacheService
{
    public static readonly NoOpServiceDetailCacheService Instance = new();

    private NoOpServiceDetailCacheService()
    {
    }

    public Task<ServiceDetailDto> GetServiceDetailAsync(
        Guid serviceId,
        Func<CancellationToken, Task<ServiceDetailDto>> factory,
        CancellationToken cancellationToken = default) => factory(cancellationToken);

    public Task InvalidateServiceDetailAsync(Guid serviceId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
