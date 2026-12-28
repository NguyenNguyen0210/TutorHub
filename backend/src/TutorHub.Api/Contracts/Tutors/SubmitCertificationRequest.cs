using System.ComponentModel.DataAnnotations;

namespace TutorHub.Api.Contracts.Tutors;

public record SubmitCertificationRequest(
    [Required, MaxLength(255)] string Title,
    [Required, MaxLength(255)] string Institution,
    DateOnly IssuedAt,
    DateOnly? ExpiresAt,
    Guid EvidenceMediaId,
    [MaxLength(80)] string? Score = null,
    Guid? ReplacesId = null
);
