using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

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
