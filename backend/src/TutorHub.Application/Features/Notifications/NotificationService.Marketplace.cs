using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed partial class NotificationService
{
    public async Task<IReadOnlyList<NotificationMessage>> CreateAsync(TutorApplicationSubmittedNotice notification, CancellationToken cancellationToken)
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

        return await CreateForRecipientsAsync(
            notification,
            recipients,
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(TutorApplicationApprovedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Hồ sơ gia sư đã được duyệt",
                    "Chúc mừng! Hồ sơ đăng ký làm gia sư trên TutorHub của bạn đã được phê duyệt.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(TutorApplicationRejectedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Cập nhật hồ sơ gia sư",
                    $"Hồ sơ đăng ký gia sư của bạn chưa được phê duyệt. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(ReviewCreatedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đánh giá mới từ học viên",
                    $"Một học viên vừa để lại đánh giá {notification.Rating} sao cho hồ sơ của bạn.")
            ],
            cancellationToken);
    }
}
