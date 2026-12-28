using TutorHub.Domain.Entities;
using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications;

public sealed partial class NotificationService
{
    public async Task<IReadOnlyList<NotificationMessage>> CreateActivationAsync(Booking booking, Enrollment enrollment, CancellationToken cancellationToken)
    {
        var payment = await CreateAsync(new PaymentSucceededNotice(
            booking.Id,
            booking.StudentProfile.UserId,
            new MoneyDto(booking.TotalPrice),
            enrollment.Id), cancellationToken);

        var activation = await CreateAsync(new EnrollmentActivatedNotice(
            enrollment.Id,
            enrollment.StudentProfileId,
            enrollment.TutorProfileId,
            booking.StudentProfile.UserId,
            booking.TutorProfile.UserId), cancellationToken);

        return [.. payment, .. activation];
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(PaymentSucceededNotice notification, CancellationToken cancellationToken)
    {
        var amount = notification.Amount.Amount.ToString("N0", ViCulture);
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Thanh toán thành công — Đã kích hoạt khóa học",
                    $"Thanh toán {amount} VNĐ đã thành công và khóa học của bạn đã được kích hoạt. Bạn có thể bắt đầu xếp lịch học cùng gia sư.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(EnrollmentActivatedNotice notification, CancellationToken cancellationToken)
    {
        // Student already receives the consolidated payment + activation notification from PaymentSucceededNotice.
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Học viên mới đăng ký",
                    "Một học viên đã hoàn tất thanh toán và kích hoạt khóa học. Bạn có thể phối hợp xếp lịch học ngay.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(EnrollmentCancelledNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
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
            cancellationToken);
    }
}
