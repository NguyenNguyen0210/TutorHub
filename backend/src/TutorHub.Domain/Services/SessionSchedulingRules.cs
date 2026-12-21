namespace TutorHub.Domain.Services;

/// <summary>
/// Pure domain logic rules for session scheduling time range, duration, and minimum notice.
/// Overlap checks run directly in PostgreSQL queries under profile row locks.
/// </summary>
public static class SessionSchedulingRules
{
    /// <summary>
    /// Checks if the time range has a positive duration (EndAt must strictly succeed StartAt).
    /// </summary>
    public static bool IsValidTimeRange(DateTime startAt, DateTime endAt)
    {
        return endAt > startAt;
    }

    /// <summary>
    /// Checks if the session duration exactly matches the expected duration in minutes.
    /// </summary>
    public static bool IsValidDuration(DateTime startAt, DateTime endAt, int expectedDurationMinutes)
    {
        return (endAt - startAt) == TimeSpan.FromMinutes(expectedDurationMinutes);
    }

    /// <summary>
    /// Checks if the requested start time satisfies the minimum advance notice duration from <paramref name="now"/>.
    /// </summary>
    public static bool HasSufficientNotice(DateTime startAt, DateTime now, TimeSpan minNotice)
    {
        return startAt >= now.Add(minNotice);
    }
}
