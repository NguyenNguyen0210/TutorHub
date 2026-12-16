namespace TutorHub.Application.Common.Events;

public record ReviewCreatedEvent(
    Guid ReviewId,
    Guid EnrollmentId,
    Guid TutorId,
    Guid TutorUserId,
    Guid StudentUserId,
    int Rating,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.ReviewCreated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Review";
    public Guid AggregateId => ReviewId;
}

public record DisputeCreatedEvent(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid RaisedByUserId,
    Guid TargetUserId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.DisputeCreated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Dispute";
    public Guid AggregateId => DisputeId;
}

public record DisputeResolvedEvent(
    Guid DisputeId,
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    string Resolution,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.DisputeResolved;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Dispute";
    public Guid AggregateId => DisputeId;
}

public record ReportCreatedEvent(
    Guid ReportId,
    Guid ReporterUserId,
    Guid TargetUserId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.ReportCreated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Report";
    public Guid AggregateId => ReportId;
}

public record ReportResolvedEvent(
    Guid ReportId,
    Guid ReportedUserId,
    Guid ReporterUserId,
    string Decision,
    string Resolution,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.ReportResolved;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Report";
    public Guid AggregateId => ReportId;
}
