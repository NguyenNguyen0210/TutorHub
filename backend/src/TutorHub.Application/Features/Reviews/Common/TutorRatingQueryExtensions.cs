using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;

namespace TutorHub.Application.Features.Reviews.Common;

internal static class TutorRatingQueryExtensions
{
    internal static async Task<(decimal RatingAvg, int TotalReviews)> GetTutorRatingAsync(
        this IAppDbContext context,
        Guid tutorProfileId,
        CancellationToken cancellationToken)
    {
        if (context.Reviews == null)
        {
            return (0m, 0);
        }

        var stats = await context.Reviews
            .AsNoTracking()
            .Where(r => !r.IsRemoved && r.Enrollment != null && r.Enrollment.TutorProfileId == tutorProfileId)
            .GroupBy(r => r.Enrollment.TutorProfileId)
            .Select(g => new
            {
                Avg = g.Average(r => (decimal)r.Rating),
                Count = g.Count()
            })
            .FirstOrDefaultAsync(cancellationToken);

        return stats == null
            ? (0m, 0)
            : (Math.Round(stats.Avg, 2), stats.Count);
    }

    internal static async Task<Dictionary<Guid, (decimal RatingAvg, int TotalReviews)>> GetTutorRatingsAsync(
        this IAppDbContext context,
        IReadOnlyCollection<Guid> tutorProfileIds,
        CancellationToken cancellationToken)
    {
        if (context.Reviews == null || tutorProfileIds.Count == 0)
        {
            return new Dictionary<Guid, (decimal, int)>();
        }

        var rows = await context.Reviews
            .AsNoTracking()
            .Where(r => !r.IsRemoved && r.Enrollment != null && tutorProfileIds.Contains(r.Enrollment.TutorProfileId))
            .GroupBy(r => r.Enrollment.TutorProfileId)
            .Select(g => new
            {
                TutorProfileId = g.Key,
                Avg = g.Average(r => (decimal)r.Rating),
                Count = g.Count()
            })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            x => x.TutorProfileId,
            x => (Math.Round(x.Avg, 2), x.Count));
    }
}
