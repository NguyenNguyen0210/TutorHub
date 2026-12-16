namespace TutorHub.Application.Common.Events;

public record TutorApplicationSubmittedEvent(
    Guid ApplicationId,
    Guid TutorUserId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.TutorApplicationSubmitted;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "TutorApplication";
    public Guid AggregateId => ApplicationId;
}

public record TutorApplicationApprovedEvent(
    Guid ApplicationId,
    Guid TutorUserId,
    Guid AdminId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.TutorApplicationApproved;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "TutorApplication";
    public Guid AggregateId => ApplicationId;
}

public record TutorApplicationRejectedEvent(
    Guid ApplicationId,
    Guid TutorUserId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.TutorApplicationRejected;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "TutorApplication";
    public Guid AggregateId => ApplicationId;
}
