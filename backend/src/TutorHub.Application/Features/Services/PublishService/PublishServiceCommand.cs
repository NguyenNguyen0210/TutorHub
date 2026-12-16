using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.PublishService;

public record PublishServiceCommand(
    Guid ServiceId
) : IRequest<ServiceDto>;
