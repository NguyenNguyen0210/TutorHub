namespace TutorHub.Application.Common.Events;

public record PaymentSucceededEvent(
    Guid BookingId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid EnrollmentId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.PaymentSucceeded;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Booking";
    public Guid AggregateId => BookingId;
}

public record EnrollmentActivatedEvent(
    Guid EnrollmentId,
    Guid StudentId,
    Guid TutorId,
    Guid StudentUserId,
    Guid TutorUserId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.EnrollmentActivated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Enrollment";
    public Guid AggregateId => EnrollmentId;
}

public record EnrollmentCancelledEvent(
    Guid EnrollmentId,
    Guid StudentUserId,
    Guid TutorUserId,
    Guid CancelledByUserId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.EnrollmentCancelled;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Enrollment";
    public Guid AggregateId => EnrollmentId;
}
