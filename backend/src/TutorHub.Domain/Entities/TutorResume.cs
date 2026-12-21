namespace TutorHub.Domain.Entities;

public enum CredentialStatus { Pending, Approved, Rejected, Superseded }
public enum StudyStatus { Studying, Graduated, Discontinued }

// Both concrete types have their own table. A pending revision never changes the published row.
public abstract class TutorQualification
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TutorProfileId { get; init; }
    public TutorProfile TutorProfile { get; init; } = null!;
    public string Title { get; init; } = default!;
    public string? Institution { get; init; }
    public Guid? EvidenceMediaId { get; init; }
    public Guid? ReplacesId { get; init; }
    public DateTime SubmittedAt { get; init; }
    public CredentialStatus Status { get; private set; }
    public Guid? ReviewedByAdminId { get; private set; }
    public DateTime? ReviewedAt { get; private set; }
    public string? RejectionReason { get; private set; }

    public void Review(Guid reviewer, DateTime now, bool approve, string? reason = null)
    {
        if (Status != CredentialStatus.Pending || (!approve && string.IsNullOrWhiteSpace(reason)))
            throw new InvalidOperationException("Review requires a pending submission and a reason for rejection.");
        Status = approve ? CredentialStatus.Approved : CredentialStatus.Rejected;
        ReviewedByAdminId = reviewer;
        ReviewedAt = now;
        RejectionReason = approve ? null : reason!.Trim();
    }

    public void Supersede()
    {
        if (Status != CredentialStatus.Approved)
            throw new InvalidOperationException("Only an approved qualification can be replaced.");
        Status = CredentialStatus.Superseded;
    }
}

public sealed class TutorEducation : TutorQualification
{
    public string? DegreeLevel { get; init; }
    public string? Major { get; init; }
    public StudyStatus? StudyStatus { get; init; }
    public int? StartYear { get; init; }
    public int? EndYear { get; init; }
}

public sealed class TutorCertification : TutorQualification
{
    public string? Score { get; init; }
    public DateOnly? IssuedAt { get; init; }
    public DateOnly? ExpiresAt { get; init; }
}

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
