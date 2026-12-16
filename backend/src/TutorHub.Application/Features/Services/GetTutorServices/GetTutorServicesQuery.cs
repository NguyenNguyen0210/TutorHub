using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.GetTutorServices;

public record GetTutorServicesQuery(
    Guid TutorProfileId
) : IRequest<IReadOnlyList<ServiceSummaryDto>>;
