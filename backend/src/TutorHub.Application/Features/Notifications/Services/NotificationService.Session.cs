using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed partial class NotificationService
{
    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(SessionScheduledNotice notification, CancellationToken cancellationToken)
    {
        var timeText = EmailTemplates.VietnamTime(notification.StartAt);
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Buổi học mới đã được xếp lịch",
                    $"Một buổi học đã được xếp lịch vào {timeText}."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Buổi học mới đã được xếp lịch",
                    $"Một buổi học đã được xếp lịch vào {timeText}.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(SessionRescheduledNotice notification, CancellationToken cancellationToken)
    {
        var timeText = EmailTemplates.VietnamTime(notification.NewStartAt);
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Buổi học đã được dời lịch",
                    $"Buổi học đã được dời sang {timeText}."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Buổi học đã được dời lịch",
                    $"Buổi học đã được dời sang {timeText}.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(SessionCancelledNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Buổi học đã bị hủy",
                    $"Buổi học đã bị hủy. Lý do: {notification.Reason}"),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Buổi học đã bị hủy",
                    $"Buổi học đã bị hủy. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }

    public async Task<IReadOnlyList<NotificationMessage>> CreateAsync(SessionReminderDueNotice notification, CancellationToken cancellationToken)
    {
        var isStillScheduled = await dbContext.Sessions
            .AsNoTracking()
            .AnyAsync(s => s.Id == notification.SessionId
                && s.Status == SessionStatus.Scheduled
                && s.StartAt == notification.StartAt
                && s.StartAt > clock.UtcNow,
                cancellationToken);

        if (!isStillScheduled)
        {
            return [];
        }

        var timeText = EmailTemplates.VietnamTime(notification.StartAt);
        return await CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Nhắc nhở buổi học sắp diễn ra",
                    $"Nhắc nhở: Bạn có buổi học đã xếp lịch vào {timeText}."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Nhắc nhở buổi học sắp diễn ra",
                    $"Nhắc nhở: Bạn có buổi học đã xếp lịch vào {timeText}.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(GracePeriodStartedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Bắt đầu thời gian đối soát buổi học",
                    "Buổi học đã kết thúc. Bạn có 12 giờ để báo cáo sự cố trước khi hệ thống tự động giải ngân cho gia sư."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Buổi học đã kết thúc — Chờ giải ngân",
                    "Buổi học đã kết thúc. Khoản thu nhập sẽ được tự động giải ngân sau 12 giờ đối soát nếu không có sự cố.")
            ],
            cancellationToken);
    }

    public async Task<IReadOnlyList<NotificationMessage>> CreateAsync(GracePeriodClosingSoonNotice notification, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var isStillAwaiting = await dbContext.Sessions
            .AsNoTracking()
            .AnyAsync(s => s.Id == notification.SessionId
                && s.Status == SessionStatus.AwaitingPayout
                && !s.IsPayoutReleased
                && !s.HasIssueReport
                && s.PayoutBlockedReason == null
                && s.GracePeriodEndsAt == notification.GracePeriodEndsAt
                && s.GracePeriodEndsAt > now,
                cancellationToken);

        var hasActiveDispute = isStillAwaiting && await dbContext.Disputes
            .AsNoTracking()
            .AnyAsync(d => d.SessionId == notification.SessionId
                && d.Status != DisputeStatus.Resolved
                && d.Status != DisputeStatus.Dismissed,
                cancellationToken);

        if (!isStillAwaiting || hasActiveDispute)
        {
            return [];
        }

        var deadlineText = EmailTemplates.VietnamTime(notification.GracePeriodEndsAt);
        return await CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Cảnh báo hết hạn báo cáo sự cố",
                    $"Cửa sổ báo cáo sự cố cho buổi học #{notification.SessionNumber} sắp đóng. Hạn chót: {deadlineText}.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(SessionCompletedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Buổi học đã hoàn tất",
                    "Thời gian đối soát 12 giờ đã kết thúc không có sự cố. Buổi học đã được đánh dấu hoàn tất."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Buổi học đã hoàn tất",
                    "Thời gian đối soát 12 giờ đã kết thúc không có sự cố. Thu nhập của bạn đã được ghi nhận vào số dư khả dụng.")
            ],
            cancellationToken);
    }
}
