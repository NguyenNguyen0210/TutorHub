using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Services.Common;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.ResumeService;

public class ResumeServiceCommandHandler : IRequestHandler<ResumeServiceCommand, ServiceDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public ResumeServiceCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<ServiceDto> Handle(ResumeServiceCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var service = await _context.Services
            .Include(s => s.TutorProfile)
                .ThenInclude(t => t.User)
            .Include(s => s.Subject)
                .ThenInclude(sub => sub.Category)
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId, cancellationToken);

        if (service == null)
        {
            throw new NotFoundException("Service", request.ServiceId);
        }

        if (service.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to resume this service.");
        }

        if (service.Status != ServiceStatus.Paused)
        {
            service.Resume(); // Throws InvalidOperationException (409) unless Paused
        }

        await ServicePublishRules.EnsureCanGoLiveAsync(_context, service, userId, cancellationToken);

        service.Resume();

        await _context.SaveChangesAsync(cancellationToken);

        return ServiceDtoMapper.FromService(
            service,
            service.Subject.Name,
            service.Subject.Category.Name
        );
    }
}
