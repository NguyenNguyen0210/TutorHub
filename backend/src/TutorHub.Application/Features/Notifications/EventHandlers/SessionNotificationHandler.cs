using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications.EventHandlers;

public sealed class SessionNotificationHandler(
    NotificationWriter writer,
    IAppDbContext dbContext,
    IClock clock,
    ILogger<SessionNotificationHandler> logger) :
    INotificationHandler<SessionScheduledEvent>,
    INotificationHandler<SessionRescheduledEvent>,
    INotificationHandler<SessionCancelledEvent>,
    INotificationHandler<SessionReminderDueEvent>,
    INotificationHandler<GracePeriodStartedEvent>,
    INotificationHandler<GracePeriodClosingSoonEvent>,
    INotificationHandler<SessionIssueReportedEvent>,
    INotificationHandler<SessionCompletedEvent>
{
    public Task Handle(SessionScheduledEvent notification, CancellationToken cancellationToken)
    {
        var timeText = EmailTemplates.VietnamTime(notification.StartAt);
        return writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public Task Handle(SessionRescheduledEvent notification, CancellationToken cancellationToken)
    {
        var timeText = EmailTemplates.VietnamTime(notification.NewStartAt);
        return writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public Task Handle(SessionCancelledEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public async Task Handle(SessionReminderDueEvent notification, CancellationToken cancellationToken)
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
            logger.LogInformation(
                "Skipping stale SessionReminderDueEvent for Session {SessionId} (StartAt={StartAt}).",
                notification.SessionId, notification.StartAt);
            return;
        }

        var timeText = EmailTemplates.VietnamTime(notification.StartAt);
        await writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public Task Handle(GracePeriodStartedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public async Task Handle(GracePeriodClosingSoonEvent notification, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var isStillAwaiting = await dbContext.Sessions
            .AsNoTracking()
            .AnyAsync(s => s.Id == notification.SessionId
                && s.Status == SessionStatus.AwaitingPayout
                && !s.IsPayoutReleased
                && !s.HasIssueReport
                && s.PayoutBlockedReason == null
                && s.GracePeriodEndsAt.HasValue
                && s.GracePeriodEndsAt.Value > now,
                cancellationToken);

        var hasActiveDispute = isStillAwaiting && await dbContext.Disputes
            .AsNoTracking()
            .AnyAsync(d => d.SessionId == notification.SessionId
                && d.Status != DisputeStatus.Resolved
                && d.Status != DisputeStatus.Dismissed,
                cancellationToken);

        if (!isStillAwaiting || hasActiveDispute)
        {
            logger.LogInformation(
                "Skipping stale GracePeriodClosingSoonEvent for Session {SessionId}.",
                notification.SessionId);
            return;
        }

        var deadlineText = EmailTemplates.VietnamTime(notification.GracePeriodEndsAt);
        await writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Cảnh báo hết hạn báo cáo sự cố",
                    $"Cửa sổ báo cáo sự cố cho buổi học #{notification.SessionNumber} sắp đóng. Hạn chót: {deadlineText}.")
            ],
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public Task Handle(SessionIssueReportedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Đã gửi báo cáo sự cố",
                    $"Bạn đã báo cáo sự cố cho buổi học: {notification.Reason}. Khoản giải ngân đã được tạm giữ để xem xét."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Học viên đã báo cáo sự cố",
                    $"Học viên đã báo cáo sự cố cho buổi học: {notification.Reason}. Khoản giải ngân đã được tạm giữ để xem xét.")
            ],
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }

    public Task Handle(SessionCompletedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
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
            NotificationRouteRegistry.Session(notification.SessionId),
            cancellationToken);
    }
}
