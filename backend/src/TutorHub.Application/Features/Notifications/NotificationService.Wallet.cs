using System.Globalization;
using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications;

public sealed partial class NotificationService
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    private static string FormatVnd(decimal amount) => amount.ToString("N0", ViCulture);

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(EarningCreatedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đã giải ngân thu nhập buổi học",
                    $"Thu nhập {FormatVnd(notification.NetPayout.Amount)} VNĐ đã được cộng vào số dư khả dụng của bạn.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(WithdrawalRequestedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đã gửi yêu cầu rút tiền",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đang chờ quản trị viên xử lý.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(WithdrawalCompletedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Rút tiền thành công",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được chuyển khoản thành công.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(WithdrawalFailedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Rút tiền thất bại",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ không thể thực hiện. Số tiền đã được hoàn lại vào số dư khả dụng. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(RefundCreatedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Đã khởi tạo hoàn tiền",
                    $"Yêu cầu hoàn tiền {FormatVnd(notification.Amount.Amount)} VNĐ cho khóa học của bạn đã được khởi tạo.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(RefundCompletedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Hoàn tiền thành công",
                    $"Khoản hoàn tiền {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được xử lý thành công.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(RefundFailedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Thông báo xử lý hoàn tiền",
                    $"Hoàn tiền tự động {FormatVnd(notification.Amount.Amount)} VNĐ gặp sự cố và cần quản trị viên xử lý thủ công. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(StudentTopUpConfirmedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Nạp tiền thành công",
                    $"Ví của bạn đã được cộng {FormatVnd(notification.Amount.Amount)} VNĐ.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(StudentTopUpRejectedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Yêu cầu nạp tiền bị từ chối",
                    $"Yêu cầu nạp tiền của bạn đã bị từ chối. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(StudentWithdrawalCompletedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Rút tiền thành công",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được xử lý thành công.")
            ],
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationMessage>> CreateAsync(StudentWithdrawalFailedNotice notification, CancellationToken cancellationToken)
    {
        return CreateForRecipientsAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Rút tiền thất bại",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ không thể thực hiện. Số tiền đã được hoàn lại vào số dư khả dụng. Lý do: {notification.Reason}")
            ],
            cancellationToken);
    }
}
