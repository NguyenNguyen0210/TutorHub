using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.GetMyServiceById;

public record GetMyServiceByIdQuery(
    Guid ServiceId
) : IRequest<ServiceDto>;
