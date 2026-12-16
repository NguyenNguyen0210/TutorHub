namespace TutorHub.Application.Features.Sessions.Scheduling;

/// <summary>
/// Application policy interface for validating session scheduling time range, duration, and minimum notice.
/// </summary>
public interface ISessionSchedulePolicy
{
    void RequireSchedulable(DateTime startAt, DateTime endAt);

    void RequireSchedulable(DateTime startAt, DateTime endAt, string operation);

    void RequireMinimumNotice(DateTime startAt, DateTime endAt, string operation = "cancelled");

    void RequireDuration(DateTime startAt, DateTime endAt, int expectedDurationMinutes);
}
