namespace TutorHub.Application.Common.Events;

public record EarningCreatedEvent(
    Guid SessionId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Gross,
    MoneyDto Fee,
    MoneyDto NetPayout,
    Guid TransactionId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.EarningCreated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "WalletTransaction";
    public Guid AggregateId => TransactionId;
}

public record RefundCreatedEvent(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid? BookingId { get; init; }

    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.RefundCreated;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Transaction";
    public Guid AggregateId => TransactionId;
}

public record RefundCompletedEvent(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid? BookingId { get; init; }

    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.RefundCompleted;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Transaction";
    public Guid AggregateId => TransactionId;
}

public record RefundFailedEvent(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid? BookingId { get; init; }

    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.RefundFailed;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Transaction";
    public Guid AggregateId => TransactionId;
}

public record WithdrawalRequestedEvent(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.WithdrawalRequested;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Withdrawal";
    public Guid AggregateId => WithdrawalId;
}

public record WithdrawalCompletedEvent(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.WithdrawalCompleted;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Withdrawal";
    public Guid AggregateId => WithdrawalId;
}

public record WithdrawalFailedEvent(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount,
    string Reason,
    Guid EventId = default,
    int EventVersion = 1,
    DateTime OccurredAt = default
) : IBusinessEvent
{
    public Guid EventId { get; init; } = EventId == default ? Guid.NewGuid() : EventId;
    public string EventType => BusinessEventTypes.WithdrawalFailed;
    public int EventVersion { get; init; } = EventVersion;
    public DateTime OccurredAt { get; init; } = OccurredAt == default ? DateTime.UtcNow : OccurredAt;
    public string AggregateType => "Withdrawal";
    public Guid AggregateId => WithdrawalId;
}
