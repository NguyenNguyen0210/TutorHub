using MediatR;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications.EventHandlers;

public sealed class DisputeNotificationHandler(NotificationWriter writer) :
    INotificationHandler<DisputeCreatedEvent>,
    INotificationHandler<DisputeResolvedEvent>,
    INotificationHandler<ReportCreatedEvent>,
    INotificationHandler<ReportResolvedEvent>
{
    public Task Handle(DisputeCreatedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.RaisedByUserId,
                    "Đã mở khiếu nại",
                    $"Một khiếu nại đã được mở cho khóa học #{notification.EnrollmentId}."),
                new NotificationRecipient(
                    notification.TargetUserId,
                    "Đã mở khiếu nại",
                    $"Một khiếu nại đã được mở cho khóa học #{notification.EnrollmentId}.")
            ],
            NotificationRouteRegistry.AdminDispute(notification.DisputeId),
            cancellationToken);
    }

    public Task Handle(DisputeResolvedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Khiếu nại đã được giải quyết",
                    $"Khiếu nại đã được giải quyết: {notification.Resolution}."),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Khiếu nại đã được giải quyết",
                    $"Khiếu nại đã được giải quyết: {notification.Resolution}.")
            ],
            NotificationRouteRegistry.AdminDispute(notification.DisputeId),
            cancellationToken);
    }

    public Task Handle(ReportCreatedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TargetUserId,
                    "Thông báo từ bộ phận An toàn & Tin cậy",
                    "Một thông báo liên quan đến hoạt động của bạn đã được tiếp nhận để quản trị viên xem xét.",
                    DeepLinkOverride: string.Empty)
            ],
            string.Empty,
            cancellationToken);
    }

    public Task Handle(ReportResolvedEvent notification, CancellationToken cancellationToken)
    {
        var recipients = new List<NotificationRecipient>
        {
            new(
                notification.ReporterUserId,
                "Báo cáo đã được xử lý",
                "TutorHub đã xem xét báo cáo của bạn. Xem kết quả xử lý trong chi tiết báo cáo.",
                DeepLinkOverride: $"/app/reports?reportId={notification.ReportId}",
                IsCriticalOverride: false)
        };

        if (notification.Decision == "WarningIssued" && notification.ReportedUserId != Guid.Empty)
        {
            recipients.Add(new NotificationRecipient(
                notification.ReportedUserId,
                "Cảnh báo từ TutorHub",
                $"TutorHub đã gửi cảnh báo về hoạt động của bạn: {notification.Resolution}",
                DeepLinkOverride: string.Empty,
                IsCriticalOverride: true));
        }

        return writer.WriteAsync(
            notification,
            recipients,
            string.Empty,
            cancellationToken);
    }
}
