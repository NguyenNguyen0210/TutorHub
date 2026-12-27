using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record SaveExperienceCommand(Guid? Id, ExperienceInput Input) : IRequest<Guid>;
