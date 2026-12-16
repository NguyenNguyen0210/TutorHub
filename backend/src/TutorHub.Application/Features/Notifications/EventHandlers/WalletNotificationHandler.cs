using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications.EventHandlers;

public sealed class WalletNotificationHandler(
    NotificationWriter writer,
    IAppDbContext dbContext,
    ILogger<WalletNotificationHandler> logger) :
    INotificationHandler<EarningCreatedEvent>,
    INotificationHandler<WithdrawalRequestedEvent>,
    INotificationHandler<WithdrawalCompletedEvent>,
    INotificationHandler<WithdrawalFailedEvent>,
    INotificationHandler<RefundCreatedEvent>,
    INotificationHandler<RefundCompletedEvent>,
    INotificationHandler<RefundFailedEvent>,
    INotificationHandler<StudentTopUpRequestedEvent>,
    INotificationHandler<StudentTopUpConfirmedEvent>,
    INotificationHandler<StudentTopUpRejectedEvent>,
    INotificationHandler<StudentWalletPaymentSucceededEvent>,
    INotificationHandler<StudentWithdrawalRequestedEvent>,
    INotificationHandler<StudentWithdrawalCompletedEvent>,
    INotificationHandler<StudentWithdrawalFailedEvent>
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    private static string FormatVnd(decimal amount) => amount.ToString("N0", ViCulture);

    public Task Handle(EarningCreatedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đã giải ngân thu nhập buổi học",
                    $"Thu nhập {FormatVnd(notification.NetPayout.Amount)} VNĐ đã được cộng vào số dư khả dụng của bạn.")
            ],
            NotificationRouteRegistry.WalletTransaction(notification.TransactionId),
            cancellationToken);
    }

    public Task Handle(WithdrawalRequestedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Đã gửi yêu cầu rút tiền",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đang chờ quản trị viên xử lý.")
            ],
            NotificationRouteRegistry.WalletWithdrawals(),
            cancellationToken);
    }

    public Task Handle(WithdrawalCompletedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Rút tiền thành công",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được chuyển khoản thành công.")
            ],
            NotificationRouteRegistry.WalletWithdrawals(),
            cancellationToken);
    }

    public Task Handle(WithdrawalFailedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.TutorUserId,
                    "Rút tiền thất bại",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ không thể thực hiện. Số tiền đã được hoàn lại vào số dư khả dụng. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.WalletWithdrawals(),
            cancellationToken);
    }

    public async Task Handle(RefundCreatedEvent notification, CancellationToken cancellationToken)
    {
        // When an instant wallet refund is already settled (Succeeded & !SettlementRequired),
        // RefundCompletedEvent delivers the single authoritative completion notification & email
        // so the student is not sent duplicate Refund Initiated + Refund Completed emails simultaneously.
        if (dbContext.Transactions != null)
        {
            var alreadySettled = await dbContext.Transactions
                .AsNoTracking()
                .AnyAsync(t => t.Id == notification.TransactionId
                    && t.Status == TransactionStatus.Succeeded
                    && !t.SettlementRequired,
                    cancellationToken);

            if (alreadySettled)
            {
                logger.LogInformation(
                    "Skipping redundant RefundCreated notification for immediately settled Transaction {TransactionId}.",
                    notification.TransactionId);
                return;
            }
        }

        await writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Đã khởi tạo hoàn tiền",
                    $"Yêu cầu hoàn tiền {FormatVnd(notification.Amount.Amount)} VNĐ cho khóa học của bạn đã được khởi tạo.")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }

    public Task Handle(RefundCompletedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Hoàn tiền thành công",
                    $"Khoản hoàn tiền {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được xử lý thành công.")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }

    public Task Handle(RefundFailedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Thông báo xử lý hoàn tiền",
                    $"Hoàn tiền tự động {FormatVnd(notification.Amount.Amount)} VNĐ gặp sự cố và cần quản trị viên xử lý thủ công. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.Enrollment(notification.EnrollmentId),
            cancellationToken);
    }

    public async Task Handle(StudentTopUpRequestedEvent notification, CancellationToken cancellationToken)
    {
        var adminUserIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var recipients = adminUserIds.Select(adminId => new NotificationRecipient(
            adminId,
            "Yêu cầu nạp tiền mới",
            $"Một học viên đã gửi yêu cầu nạp {FormatVnd(notification.Amount.Amount)} VNĐ (Mã tham chiếu: {notification.TransferReference})."));

        await writer.WriteAsync(
            notification,
            recipients,
            NotificationRouteRegistry.AdminStudentTopUps(notification.TopUpRequestId),
            cancellationToken);
    }

    public Task Handle(StudentTopUpConfirmedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Nạp tiền thành công",
                    $"Ví của bạn đã được cộng {FormatVnd(notification.Amount.Amount)} VNĐ.")
            ],
            NotificationRouteRegistry.StudentWallet(),
            cancellationToken);
    }

    public Task Handle(StudentTopUpRejectedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Yêu cầu nạp tiền bị từ chối",
                    $"Yêu cầu nạp tiền của bạn đã bị từ chối. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.StudentWallet(),
            cancellationToken);
    }

    public Task Handle(StudentWalletPaymentSucceededEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Thanh toán khóa học thành công",
                    $"Bạn đã thanh toán thành công {FormatVnd(notification.Amount.Amount)} VNĐ từ Ví học viên.")
            ],
            NotificationRouteRegistry.StudentWallet(),
            cancellationToken);
    }

    public async Task Handle(StudentWithdrawalRequestedEvent notification, CancellationToken cancellationToken)
    {
        var adminUserIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var recipients = adminUserIds.Select(adminId => new NotificationRecipient(
            adminId,
            "Yêu cầu rút tiền học viên mới",
            $"Một học viên đã yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ."));

        await writer.WriteAsync(
            notification,
            recipients,
            NotificationRouteRegistry.AdminStudentWithdrawals(),
            cancellationToken);
    }

    public Task Handle(StudentWithdrawalCompletedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Rút tiền thành công",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ của bạn đã được xử lý thành công.")
            ],
            NotificationRouteRegistry.StudentWallet(),
            cancellationToken);
    }

    public Task Handle(StudentWithdrawalFailedEvent notification, CancellationToken cancellationToken)
    {
        return writer.WriteAsync(
            notification,
            [
                new NotificationRecipient(
                    notification.StudentUserId,
                    "Rút tiền thất bại",
                    $"Yêu cầu rút {FormatVnd(notification.Amount.Amount)} VNĐ không thể thực hiện. Số tiền đã được hoàn lại vào số dư khả dụng. Lý do: {notification.Reason}")
            ],
            NotificationRouteRegistry.StudentWallet(),
            cancellationToken);
    }
}
