using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record CertificationInput(
    [Required, MaxLength(255)] string Title,
    [Required, MaxLength(255)] string Institution,
    DateOnly IssuedAt, DateOnly? ExpiresAt, Guid EvidenceMediaId,
    [MaxLength(80)] string? Score = null, Guid? ReplacesId = null);
