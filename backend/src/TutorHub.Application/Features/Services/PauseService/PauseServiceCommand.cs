using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.PauseService;

public record PauseServiceCommand(
    Guid ServiceId
) : IRequest<ServiceDto>;
