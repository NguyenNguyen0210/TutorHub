using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record EducationInput(
    [Required, MaxLength(255)] string Institution,
    [Required, MaxLength(100)] string DegreeLevel,
    [Required, MaxLength(255)] string Major,
    StudyStatus? StudyStatus, int StartYear, int? EndYear, Guid EvidenceMediaId, Guid? ReplacesId = null);

public record CertificationInput(
    [Required, MaxLength(255)] string Title,
    [Required, MaxLength(255)] string Institution,
    DateOnly IssuedAt, DateOnly? ExpiresAt, Guid EvidenceMediaId,
    [MaxLength(80)] string? Score = null, Guid? ReplacesId = null);

public record ExperienceInput(
    [Required, MaxLength(255)] string Organization,
    [Required, MaxLength(255)] string Position,
    DateOnly StartDate, DateOnly? EndDate,
    [MaxLength(1500)] string? Description = null);

public record ReviewInput(bool? Approve, [MaxLength(1000)] string? Reason = null);

public record ExperienceDto(Guid Id, string Organization, string Position, DateOnly StartDate, DateOnly? EndDate, string? Description)
{
    public static ExperienceDto From(TutorExperience x) =>
        new(x.Id, x.Organization, x.Position, x.StartDate, x.EndDate, x.Description);
}

// Private response for the owner or an administrator only.
public record QualificationDto(Guid Id, string Kind, string Title, string? Institution, string Status,
    Guid? EvidenceMediaId, string? RejectionReason, Guid? ReplacesId, DateTime SubmittedAt, string? TutorName,
    string? DegreeLevel, string? Major, string? StudyStatus, int? StartYear, int? EndYear,
    string? Score, DateOnly? IssuedAt, DateOnly? ExpiresAt)
{
    public static QualificationDto From(TutorQualification item, string? tutorName = null)
    {
        var e = item as TutorEducation;
        var c = item as TutorCertification;
        return new(item.Id, e == null ? "certifications" : "educations", item.Title, item.Institution,
            item.Status.ToString(), item.EvidenceMediaId, item.RejectionReason, item.ReplacesId,
            item.SubmittedAt, tutorName, e?.DegreeLevel, e?.Major, e?.StudyStatus?.ToString(),
            e?.StartYear, e?.EndYear, c?.Score, c?.IssuedAt, c?.ExpiresAt);
    }
}

public record ResumeDto(List<QualificationDto> Qualifications, List<ExperienceDto> Experiences);
public record GetResumeQuery : IRequest<ResumeDto>;
public record GetPendingQualificationsQuery : IRequest<List<QualificationDto>>;
public record SubmitEducationCommand(EducationInput Input) : IRequest<Guid>;
public record SubmitCertificationCommand(CertificationInput Input) : IRequest<Guid>;
public record ReviewQualificationCommand(string Kind, Guid Id, ReviewInput Input) : IRequest<Guid>;
public record RemoveQualificationCommand(string Kind, Guid Id) : IRequest<Guid>;
public record SaveExperienceCommand(Guid? Id, ExperienceInput Input) : IRequest<Guid>;
public record DeleteExperienceCommand(Guid Id) : IRequest<Guid>;
