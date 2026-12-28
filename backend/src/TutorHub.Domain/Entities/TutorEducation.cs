using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public sealed class TutorEducation : TutorQualification
{
    public string? DegreeLevel { get; init; }
    public string? Major { get; init; }
    public StudyStatus? StudyStatus { get; init; }
    public int? StartYear { get; init; }
    public int? EndYear { get; init; }
}
