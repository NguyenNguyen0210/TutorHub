using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.AdminForceUnpublishService;

public record AdminForceUnpublishServiceCommand(
    Guid ServiceId,
    string? Reason = null
) : IRequest<ServiceDto>;
