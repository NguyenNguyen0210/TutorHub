namespace TutorHub.Domain.Entities;

public class Conversation
{
    public Guid Id { get; set; }

    // Canonical Participants (1 Student, 1 Tutor)
    public Guid StudentProfileId { get; set; }
    public StudentProfile StudentProfile { get; set; } = default!;

    public Guid TutorProfileId { get; set; }
    public TutorProfile TutorProfile { get; set; } = default!;

    // Timestamps
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ICollection<Message> Messages { get; set; } = new List<Message>();
}
