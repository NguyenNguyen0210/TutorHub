using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record DeleteExperienceCommand(Guid Id) : IRequest<Guid>;
