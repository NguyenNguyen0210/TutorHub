using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Features.Notifications.GetNotification;

public record GetNotificationQuery(Guid Id) : IRequest<NotificationDto>;

public class GetNotificationQueryHandler(IAppDbContext context, ICurrentUserService currentUser)
    : IRequestHandler<GetNotificationQuery, NotificationDto>
{
    public async Task<NotificationDto> Handle(GetNotificationQuery request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserIdOrThrow();
        var item = await context.Notifications.AsNoTracking()
            .Where(n => n.Id == request.Id && n.UserId == userId)
            .Select(n => new NotificationDto {
                Id = n.Id, UserId = n.UserId, Title = n.Title, Message = n.Message,
                Type = n.Type, DeepLink = n.DeepLink, IsRead = n.IsRead, ReadAt = n.ReadAt,
                IsCritical = n.IsCritical, EventId = n.EventId,
                DeduplicationKey = n.DeduplicationKey, CreatedAt = n.CreatedAt
            }).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Notification", request.Id);

        return item;
    }
}
