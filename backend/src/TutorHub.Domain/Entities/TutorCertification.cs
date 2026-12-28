namespace TutorHub.Domain.Entities;

public sealed class TutorCertification : TutorQualification
{
    public string? Score { get; init; }
    public DateOnly? IssuedAt { get; init; }
    public DateOnly? ExpiresAt { get; init; }
}
