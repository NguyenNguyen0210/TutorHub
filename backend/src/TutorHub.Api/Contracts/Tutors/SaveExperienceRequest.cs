using System.ComponentModel.DataAnnotations;

namespace TutorHub.Api.Contracts.Tutors;

public record SaveExperienceRequest(
    [Required, MaxLength(255)] string Organization,
    [Required, MaxLength(255)] string Position,
    DateOnly StartDate,
    DateOnly? EndDate,
    [MaxLength(1500)] string? Description = null
);
