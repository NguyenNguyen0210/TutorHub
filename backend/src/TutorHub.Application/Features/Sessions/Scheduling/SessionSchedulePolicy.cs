using Microsoft.Extensions.Options;
using TutorHub.Application.Options;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Sessions.Scheduling;

public sealed class SessionSchedulePolicy
{
    private readonly int _noticeHours;
    private readonly IClock _clock;

    public SessionSchedulePolicy(IOptions<SchedulingOptions> options, IClock clock)
    {
        var noticeHours = options.Value.MinimumNoticeHours;
        if (noticeHours < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), noticeHours, "Minimum notice hours cannot be negative.");
        }

        _noticeHours = noticeHours;
        _clock = clock;
    }

    /// <summary>
    /// Validates UTC kind, positive time range, and minimum advance notice for scheduling,
    /// rescheduling, or cancelling a session. Must be called after acquiring scheduling locks.
    /// </summary>
    public void RequireMinimumNotice(DateTime startAt, DateTime endAt, string operation = "scheduled")
    {
        if (startAt.Kind != DateTimeKind.Utc || endAt.Kind != DateTimeKind.Utc)
        {
            throw new BadRequestException("StartAt and EndAt must be in UTC format (ISO 8601 with Z).");
        }

        if (!SessionSchedulingRules.IsValidTimeRange(startAt, endAt))
        {
            throw new BadRequestException("End time must be after start time.");
        }

        if (!SessionSchedulingRules.HasSufficientNotice(startAt, _clock.UtcNow, TimeSpan.FromHours(_noticeHours)))
        {
            throw new BadRequestException($"Sessions must be {operation} at least {_noticeHours} hours in advance.");
        }
    }

    public void RequireDuration(DateTime startAt, DateTime endAt, int expectedDurationMinutes)
    {
        if (!SessionSchedulingRules.IsValidDuration(startAt, endAt, expectedDurationMinutes))
        {
            throw new BadRequestException(
                $"Session duration must be exactly {expectedDurationMinutes} minutes according to the purchased service package.");
        }
    }
}
