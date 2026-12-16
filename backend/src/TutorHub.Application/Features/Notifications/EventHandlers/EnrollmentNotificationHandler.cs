using System.Globalization;
using MediatR;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications.EventHandlers;

public sealed class EnrollmentNotificationHandler(NotificationWriter writer) :
    INotificationHandler<PaymentSucceededEvent>,
    INotificationHandler<EnrollmentActivatedEvent>,
    INotificationHandler<EnrollmentCancelledEvent>
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    public Task Handle(PaymentSucceededEvent notification, CancellationToken cancellationToken)
    {
        var amount = notification.Amount.Amount.ToString("N0", ViCulture);
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Thanh toán thành công — Đã kích hoạt khóa học",
                    $"Thanh toán {amount} VNĐ đã thành công và khóa học của bạn đã được kích hoạt. Bạn có thể bắt đầu xếp lịch học cùng gia sư.")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }

    public Task Handle(EnrollmentActivatedEvent notification, CancellationToken cancellationToken)
    {
        // Student already receives the consolidated payment + activation notification from PaymentSucceededEvent.
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Học viên mới đăng ký",
                    "Một học viên đã hoàn tất thanh toán và kích hoạt khóa học. Bạn có thể phối hợp xếp lịch học ngay.")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }

    public Task Handle(EnrollmentCancelledEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Khóa học đã bị hủy",
                    $"Khóa học #{notification.EnrollmentId} đã bị hủy. Lý do: {notification.Reason}"),
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Khóa học đã bị hủy",
                    $"Khóa học #{notification.EnrollmentId} đã bị hủy. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }
}
