using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record ReviewQualificationCommand(string Kind, Guid Id, ReviewInput Input) : IRequest<Guid>;
