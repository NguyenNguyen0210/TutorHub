namespace TutorHub.Domain.Entities;

public sealed class TutorExperience
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TutorProfileId { get; init; }
    public string Organization { get; set; } = default!;
    public string Position { get; set; } = default!;
    public string? Description { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
}
