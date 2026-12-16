namespace TutorHub.Application.Common.Events;

public record SessionScheduledEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime StartAt,
    DateTime EndAt,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionScheduled;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record SessionRescheduledEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime PreviousStartAt,
    DateTime PreviousEndAt,
    DateTime NewStartAt,
    DateTime NewEndAt,
    Guid? RescheduleRequestId = null,
    Guid? AcceptedByUserId = null,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public DateTime OldStartAt => PreviousStartAt; // Backwards-compatible alias
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionRescheduled;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record SessionCancelledEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionCancelled;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record SessionReminderDueEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime StartAt,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionReminderDue;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record GracePeriodClosingSoonEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    int SessionNumber,
    DateTime GracePeriodEndsAt,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.GracePeriodClosingSoon;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record GracePeriodStartedEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    DateTime GracePeriodEndsAt,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.GracePeriodStarted;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record SessionIssueReportedEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionIssueReported;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}

public record SessionCompletedEvent(
    Guid SessionId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    MoneyDto EarningAmount,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.SessionCompleted;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Session";
    public Guid AggregateId => SessionId;
}
