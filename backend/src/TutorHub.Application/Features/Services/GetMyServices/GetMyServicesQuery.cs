using MediatR;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.GetMyServices;

public record GetMyServicesQuery(
    ServiceStatus? Status = null
) : IRequest<IReadOnlyList<ServiceDto>>;
