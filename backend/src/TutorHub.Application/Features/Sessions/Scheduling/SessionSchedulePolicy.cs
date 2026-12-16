using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Options;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Sessions.Scheduling;

public sealed class SessionSchedulePolicy : ISessionSchedulePolicy
{
    private readonly int _noticeHours;
    private readonly IClock _clock;

    public SessionSchedulePolicy(IOptions<SchedulingOptions> options, IClock clock)
        : this(options.Value.MinimumNoticeHours, clock)
    {
    }

    public SessionSchedulePolicy(int noticeHours, IClock clock)
    {
        if (noticeHours < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(noticeHours), noticeHours, "Minimum notice hours cannot be negative.");
        }

        _noticeHours = noticeHours;
        _clock = clock;
    }

    public void RequireSchedulable(DateTime startAt, DateTime endAt) => RequireSchedulable(startAt, endAt, "scheduled");

    public void RequireMinimumNotice(DateTime startAt, DateTime endAt, string operation = "cancelled") =>
        RequireSchedulable(startAt, endAt, operation);

    public void RequireSchedulable(DateTime startAt, DateTime endAt, string operation)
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
