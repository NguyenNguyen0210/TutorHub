using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.DTOs;

public record TutorCredentialDto(
    string Id, string Kind, string Type, string Title, string? Institution,
    string? Major, bool IsApproved, DateTime? ReviewedAt, string? StudyStatus = null,
    int? StartYear = null, int? EndYear = null, string? Score = null, DateOnly? IssuedAt = null, DateOnly? ExpiresAt = null)
{
    public static List<TutorCredentialDto> Published(TutorProfile tutor, DateOnly today)
    {
        var degrees = tutor.Educations.Where(e => e.Status == CredentialStatus.Approved)
            .OrderByDescending(e => e.ReviewedAt)
            .Select(e => new TutorCredentialDto($"degree-{e.Id}", "degree", e.DegreeLevel ?? "Học vấn",
                e.Title, e.Institution, e.Major, e.ReviewedByAdminId.HasValue && e.ReviewedAt.HasValue,
                e.ReviewedAt, e.StudyStatus?.ToString(), e.StartYear, e.EndYear));
        var certificates = tutor.Certifications.Where(c => c.Status == CredentialStatus.Approved &&
                (c.ExpiresAt == null || c.ExpiresAt >= today))
            .OrderByDescending(c => c.ReviewedAt)
            .Select(c => new TutorCredentialDto($"certificate-{c.Id}", "certificate", "Chứng chỉ",
                c.Title, c.Institution, null, c.ReviewedByAdminId.HasValue && c.ReviewedAt.HasValue,
                c.ReviewedAt, Score: c.Score, IssuedAt: c.IssuedAt, ExpiresAt: c.ExpiresAt));
        return degrees.Concat(certificates).ToList();
    }
}
