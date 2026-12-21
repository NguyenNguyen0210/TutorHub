using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Services.Common;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.PublishService;

public class PublishServiceCommandHandler : IRequestHandler<PublishServiceCommand, ServiceDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public PublishServiceCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<ServiceDto> Handle(PublishServiceCommand request, CancellationToken cancellationToken)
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
            throw new ForbiddenException("You do not have permission to publish this service.");
        }

        if (service.Status == ServiceStatus.SuspendedByAdmin)
        {
            service.Publish(); // Throws InvalidOperationException (409) with admin-suspension message
        }

        await ServicePublishRules.EnsureCanGoLiveAsync(_context, service, userId, cancellationToken);

        service.Publish();

        await _context.SaveChangesAsync(cancellationToken);

        return ServiceDtoMapper.FromService(
            service,
            service.Subject.Name,
            service.Subject.Category.Name
        );
    }
}
