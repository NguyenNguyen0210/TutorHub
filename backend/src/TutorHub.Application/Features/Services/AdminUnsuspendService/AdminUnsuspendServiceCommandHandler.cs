using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.AdminUnsuspendService;

public class AdminUnsuspendServiceCommandHandler : IRequestHandler<AdminUnsuspendServiceCommand, ServiceDto>
{
    private readonly IAppDbContext _context;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IServiceDetailCacheService _serviceCache;
    private readonly ITutorProfileCacheService _tutorCache;

    public AdminUnsuspendServiceCommandHandler(
        IAppDbContext context,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IServiceDetailCacheService? serviceCache = null,
        ITutorProfileCacheService? tutorCache = null)
    {
        _context = context;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _serviceCache = serviceCache ?? NoOpServiceDetailCacheService.Instance;
        _tutorCache = tutorCache ?? NoOpTutorProfileCacheService.Instance;
    }

    public async Task<ServiceDto> Handle(AdminUnsuspendServiceCommand request, CancellationToken cancellationToken)
    {
        var adminUserId = _currentUserService.UserIdOrThrow();
        var trimmedReason = request.Reason?.Trim();
        if (trimmedReason != null && trimmedReason.Length > 500)
        {
            throw new BadRequestException("Lý do mở đình chỉ tối đa 500 ký tự.");
        }

        var service = await _context.Services
            .Include(s => s.Subject)
                .ThenInclude(sub => sub.Category)
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId, cancellationToken);

        if (service == null)
        {
            throw new NotFoundException("Service", request.ServiceId);
        }

        if (service.Status != ServiceStatus.SuspendedByAdmin)
        {
            throw new ConflictException("Gói học không ở trạng thái bị đình chỉ.");
        }

        var previousStatus = service.Status.ToString();
        service.UnsuspendByAdmin();

        await _auditLogService.LogAsync(
            action: "SERVICE_UNSUSPENDED",
            entityName: "Service",
            entityId: service.Id.ToString(),
            userId: adminUserId,
            oldValues: new { status = previousStatus },
            newValues: new { status = service.Status.ToString(), reason = string.IsNullOrWhiteSpace(trimmedReason) ? null : trimmedReason },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        await _serviceCache.InvalidateServiceDetailAsync(service.Id, cancellationToken);
        await _tutorCache.InvalidateTutorProfileAsync(service.TutorProfileId, cancellationToken);

        return ServiceDtoMapper.FromService(
            service,
            service.Subject.Name,
            service.Subject.Category.Name
        );
    }
}
