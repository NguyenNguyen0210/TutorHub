namespace TutorHub.Application.Common.Notifications;

public abstract record Notice(string EventType)
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
