using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications;

public sealed partial class NotificationService
{
    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(DisputeCreatedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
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
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(DisputeResolvedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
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
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(ReportCreatedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TargetUserId,
                    "Thông báo từ bộ phận An toàn & Tin cậy",
                    "Một thông báo liên quan đến hoạt động của bạn đã được tiếp nhận để quản trị viên xem xét.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(ReportResolvedNotice notification, CancellationToken cancellationToken)
    {
        var recipients = new List<NotificationRecipient>
        {
            new(
                notification.ReporterUserId,
                "Báo cáo đã được xử lý",
                "TutorHub đã xem xét báo cáo của bạn. Xem kết quả xử lý trong chi tiết báo cáo.",
                IsCriticalOverride: false)
        };

        if (notification.Decision == "WarningIssued" && notification.ReportedUserId != Guid.Empty)
        {
            recipients.Add(new NotificationRecipient(
                notification.ReportedUserId,
                "Cảnh báo từ TutorHub",
                $"TutorHub đã gửi cảnh báo về hoạt động của bạn: {notification.Resolution}",
                IsCriticalOverride: true));
        }

        return CreateForRecipientsAsync(
            notification,
            recipients,
            cancellationToken);
    }
}
