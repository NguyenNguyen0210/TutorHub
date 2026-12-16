using MediatR;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.ResumeService;

public record ResumeServiceCommand(
    Guid ServiceId
) : IRequest<ServiceDto>;
