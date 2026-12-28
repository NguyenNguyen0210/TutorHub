using System.ComponentModel.DataAnnotations;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.Resume;

public record EducationInput(
    [Required, MaxLength(255)] string Institution,
    [Required, MaxLength(100)] string DegreeLevel,
    [Required, MaxLength(255)] string Major,
    StudyStatus? StudyStatus, int StartYear, int? EndYear, Guid EvidenceMediaId, Guid? ReplacesId = null);
