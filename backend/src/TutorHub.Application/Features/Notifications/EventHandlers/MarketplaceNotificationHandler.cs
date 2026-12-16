using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications.EventHandlers;

public sealed class MarketplaceNotificationHandler(
    NotificationWriter writer,
    IAppDbContext dbContext) :
    INotificationHandler<TutorApplicationSubmittedEvent>,
    INotificationHandler<TutorApplicationApprovedEvent>,
    INotificationHandler<TutorApplicationRejectedEvent>,
    INotificationHandler<ReviewCreatedEvent>
{
    public async Task Handle(TutorApplicationSubmittedEvent notification, CancellationToken cancellationToken)
    {
        var adminUserIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var recipients = adminUserIds.Select(adminId => new NotificationRecipient(
            adminId,
            "Hồ sơ đăng ký gia sư mới",
            "Có một hồ sơ đăng ký làm gia sư mới đang chờ bạn xét duyệt."));

        await writer.WriteAsync(
            notification,
            recipients,
            NotificationRouteRegistry.AdminTutorApplication(notification.ApplicationId),
            cancellationToken);
    }

    public Task Handle(TutorApplicationApprovedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Hồ sơ gia sư đã được duyệt",
                    "Chúc mừng! Hồ sơ đăng ký làm gia sư trên TutorHub của bạn đã được phê duyệt.")
            ],
            NotificationRouteRegistry.TutorProfileMine(),
            cancellationToken);
    }

    public Task Handle(TutorApplicationRejectedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Cập nhật hồ sơ gia sư",
                    $"Hồ sơ đăng ký gia sư của bạn chưa được phê duyệt. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.TutorApplicationMine(),
            cancellationToken);
    }

    public Task Handle(ReviewCreatedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đánh giá mới từ học viên",
                    $"Một học viên vừa để lại đánh giá {notification.Rating} sao cho hồ sơ của bạn.")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }
}
