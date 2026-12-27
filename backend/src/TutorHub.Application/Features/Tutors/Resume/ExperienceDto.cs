using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record ExperienceDto(Guid Id, string Organization, string Position, DateOnly StartDate, DateOnly? EndDate, string? Description)
{
    public static ExperienceDto From(TutorExperience x) =>
        new(x.Id, x.Organization, x.Position, x.StartDate, x.EndDate, x.Description);
}
