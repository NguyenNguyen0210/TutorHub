using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.UnpublishService;

public record UnpublishServiceCommand(
    Guid ServiceId
) : IRequest<ServiceDto>;
