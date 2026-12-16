using MediatR;
using TutorHub.Application.Features.Tutors.DTOs;

namespace TutorHub.Application.Features.TutorApplications.GetMyTutorApplication;

public record GetMyTutorApplicationQuery : IRequest<TutorApplicationDto?>;
