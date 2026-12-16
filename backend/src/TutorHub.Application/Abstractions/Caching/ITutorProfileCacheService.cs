using TutorHub.Application.Features.Tutors.DTOs;

namespace TutorHub.Application.Abstractions.Caching;

/// <summary>
/// Read-through cache for public tutor profile views.
/// The factory receives the cache's own CancellationToken so stampede waiters
/// are not aborted when only the first caller cancels.
/// </summary>
public interface ITutorProfileCacheService
{
    Task<TutorProfileDto> GetTutorProfileAsync(
        Guid tutorProfileId,
        Func<CancellationToken, Task<TutorProfileDto>> factory,
        CancellationToken cancellationToken = default);

    /// <summary>Drops the cached tutor profile entry.</summary>
    Task InvalidateTutorProfileAsync(Guid tutorProfileId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pass-through used in unit tests when caching is omitted.
/// </summary>
public sealed class NoOpTutorProfileCacheService : ITutorProfileCacheService
{
    public static readonly NoOpTutorProfileCacheService Instance = new();

    private NoOpTutorProfileCacheService()
    {
    }

    public Task<TutorProfileDto> GetTutorProfileAsync(
        Guid tutorProfileId,
        Func<CancellationToken, Task<TutorProfileDto>> factory,
        CancellationToken cancellationToken = default) => factory(cancellationToken);

    public Task InvalidateTutorProfileAsync(Guid tutorProfileId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
