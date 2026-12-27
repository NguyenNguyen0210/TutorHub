using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record RemoveQualificationCommand(string Kind, Guid Id) : IRequest<Guid>;
