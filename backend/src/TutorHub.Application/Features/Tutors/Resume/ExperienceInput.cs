using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record ExperienceInput(
    [Required, MaxLength(255)] string Organization,
    [Required, MaxLength(255)] string Position,
    DateOnly StartDate, DateOnly? EndDate,
    [MaxLength(1500)] string? Description = null);
