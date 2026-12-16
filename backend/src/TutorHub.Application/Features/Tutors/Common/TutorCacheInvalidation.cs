using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Application.Features.Tutors.Common;

/// <summary>
/// Invalidates a tutor's cached public profile together with every cached
/// ServiceDetail belonging to that tutor (since ServiceDetail embeds tutor info).
/// </summary>
internal static class TutorCacheInvalidation
{
    internal static async Task InvalidateTutorAndServicesAsync(
        IAppDbContext context,
        ITutorProfileCacheService tutorCache,
        IServiceDetailCacheService serviceCache,
        Guid tutorProfileId,
        CancellationToken cancellationToken)
    {
        if (serviceCache is NoOpServiceDetailCacheService)
        {
            await tutorCache.InvalidateTutorProfileAsync(tutorProfileId, cancellationToken);
            return;
        }

        var serviceIds = await context.Services
            .AsNoTracking()
            .Where(s => s.TutorProfileId == tutorProfileId)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        await InvalidateTutorAndServicesAsync(tutorCache, serviceCache, tutorProfileId, serviceIds, cancellationToken);
    }

    internal static async Task InvalidateTutorAndServicesAsync(
        ITutorProfileCacheService tutorCache,
        IServiceDetailCacheService serviceCache,
        Guid tutorProfileId,
        IEnumerable<Guid> serviceIds,
        CancellationToken cancellationToken)
    {
        await tutorCache.InvalidateTutorProfileAsync(tutorProfileId, cancellationToken);

        foreach (var serviceId in serviceIds)
        {
            await serviceCache.InvalidateServiceDetailAsync(serviceId, cancellationToken);
        }
    }
}
