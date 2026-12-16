using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.AdminUnsuspendService;

public record AdminUnsuspendServiceCommand(Guid ServiceId, string? Reason = null) : IRequest<ServiceDto>;
