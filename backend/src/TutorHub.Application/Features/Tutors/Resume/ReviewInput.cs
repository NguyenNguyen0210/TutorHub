using System.ComponentModel.DataAnnotations;
using MediatR;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.Resume;

public record ReviewInput(bool? Approve, [MaxLength(1000)] string? Reason = null);
