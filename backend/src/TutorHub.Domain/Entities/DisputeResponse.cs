namespace TutorHub.Domain.Entities;

/// <summary>An immutable explanation submitted by a dispute participant.</summary>
public class DisputeResponse
{
    public Guid Id { get; init; }
    public Guid DisputeId { get; init; }
    public Dispute Dispute { get; set; } = default!;
    public Guid AuthorUserId { get; init; }
    public User AuthorUser { get; set; } = default!;
    public string Content { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
}
