using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed record NotificationMessage(
    Notification Item, Notice Content, string Email, string FullName, UserRole Role);

internal sealed record NotificationRecipient(
    Guid UserId,
    string Title,
    string Message,
    bool? IsCriticalOverride = null);

// No per-request delivery state. The caller sends only the messages from its committed transaction.
public sealed partial class NotificationService(
    IAppDbContext dbContext,
    IEmailSender email,
    IClock clock,
    IOptions<EmailOptions> options,
    ILogger<NotificationService> logger,
    IRealtimeNotifier? realtime = null)
{
    private async Task<IReadOnlyList<NotificationMessage>> CreateForRecipientsAsync(
        Notice notice,
        IEnumerable<NotificationRecipient> recipients,
        CancellationToken cancellationToken)
    {
        var recipientList = recipients
            .Where(r => r.UserId != Guid.Empty)
            .DistinctBy(r => r.UserId)
            .ToList();

        if (recipientList.Count == 0)
        {
            return [];
        }

        var userIds = recipientList.Select(r => r.UserId).ToList();
        var users = await dbContext.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id) && u.Status == AccountStatus.Active)
            .Select(u => new { u.Id, u.Email, u.FullName, u.Role })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        if (users.Count == 0)
        {
            return [];
        }

        var deduplicationKey = NotificationIdentity.ForEvent(notice);
        var existingUserIds = await dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.Type == notice.EventType &&
                        n.DeduplicationKey == deduplicationKey &&
                        userIds.Contains(n.UserId))
            .Select(n => n.UserId)
            .ToHashSetAsync(cancellationToken);

        // An earlier call in the same transaction may have added a notification before SaveChanges.
        if (dbContext.Notifications.Local is { } local)
        {
            existingUserIds.UnionWith(local
                .Where(n => n.Type == notice.EventType && n.DeduplicationKey == deduplicationKey)
                .Select(n => n.UserId));
        }

        var now = clock.UtcNow;
        var isCriticalDefault = NotificationDeliveryPolicy.IsCriticalNotification(notice.EventType);

        var messages = new List<NotificationMessage>();
        foreach (var recipient in recipientList)
        {
            if (existingUserIds.Contains(recipient.UserId) || !users.TryGetValue(recipient.UserId, out var user))
            {
                continue;
            }

            var notificationId = Guid.NewGuid();
            var notification = new Notification
            {
                Id = notificationId,
                UserId = recipient.UserId,
                Title = recipient.Title,
                Message = recipient.Message,
                Type = notice.EventType,
                DeepLink = ResolveDeepLink(notice, user.Role, recipient.UserId),
                IsCritical = recipient.IsCriticalOverride ?? isCriticalDefault,
                EventId = notice.EventId,
                DeduplicationKey = deduplicationKey,
                CreatedAt = now
            };

            dbContext.Notifications.Add(notification);
            messages.Add(new NotificationMessage(notification, notice, user.Email, user.FullName, user.Role));
        }

        return messages;
    }

    private static string ResolveDeepLink(Notice notice, UserRole role, Guid recipientId)
    {
        var workspace = role == UserRole.Student ? "student" : "tutor";
        string Enrollment(Guid id) => $"/{workspace}/enrollments/{id}";
        string Session(Guid id) => $"/{workspace}/sessions/{id}";
        string Withdrawal(Guid id) => $"/{workspace}/wallet?tab=withdrawals&recordId={id}";
        string Dispute(Guid id) => role == UserRole.Admin ? $"/admin/disputes/{id}" : $"/app/disputes/{id}";
        string Refund(Guid enrollmentId, Guid? bookingId) =>
            enrollmentId == Guid.Empty && bookingId.HasValue
                ? $"/student/wallet?tab=payments&bookingId={bookingId}"
                : Enrollment(enrollmentId);

        return notice switch
        {
            TutorApplicationSubmittedNotice e => $"/admin/tutor-applications?applicationId={e.ApplicationId}",
            TutorApplicationApprovedNotice => "/tutor/profile",
            TutorApplicationRejectedNotice => "/tutor/application",
            ReviewCreatedNotice e => $"/tutors/{e.TutorId}#danh-gia",

            PaymentSucceededNotice e => Enrollment(e.EnrollmentId),
            EnrollmentActivatedNotice e => Enrollment(e.EnrollmentId),
            EnrollmentCancelledNotice e => Enrollment(e.EnrollmentId),
            SessionScheduledNotice e => Session(e.SessionId),
            SessionRescheduledNotice e => Session(e.SessionId),
            SessionCancelledNotice e => Session(e.SessionId),
            SessionReminderDueNotice e => Session(e.SessionId),
            GracePeriodStartedNotice e => Session(e.SessionId),
            GracePeriodClosingSoonNotice e => Session(e.SessionId),
            SessionCompletedNotice e => Session(e.SessionId),
            EarningCreatedNotice e => Session(e.SessionId),

            RefundCreatedNotice e => Refund(e.EnrollmentId, e.BookingId),
            RefundCompletedNotice e => Refund(e.EnrollmentId, e.BookingId),
            RefundFailedNotice e => Refund(e.EnrollmentId, e.BookingId),
            WithdrawalRequestedNotice e => Withdrawal(e.WithdrawalId),
            WithdrawalCompletedNotice e => Withdrawal(e.WithdrawalId),
            WithdrawalFailedNotice e => Withdrawal(e.WithdrawalId),
            StudentTopUpConfirmedNotice e => $"/student/wallet?tab=topups&recordId={e.TopUpRequestId}",
            StudentTopUpRejectedNotice e => $"/student/wallet?tab=topups&recordId={e.TopUpRequestId}",
            StudentWithdrawalCompletedNotice e => $"/student/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            StudentWithdrawalFailedNotice e => $"/student/wallet?tab=withdrawals&recordId={e.WithdrawalId}",

            DisputeCreatedNotice e => Dispute(e.DisputeId),
            DisputeResolvedNotice e => Dispute(e.DisputeId),
            // Only the reporter may open the private report.
            ReportResolvedNotice e when e.ReporterUserId == recipientId => $"/app/reports?reportId={e.ReportId}",
            _ => string.Empty
        };
    }

    // Call only after the business transaction commits. Each channel can fail independently.
    public async Task SendAsync(IEnumerable<NotificationMessage> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
        {
            if (cancellationToken.IsCancellationRequested) break;

            var item = message.Item;
            if (realtime != null)
            {
                await TrySendAsync(item, "SignalR", token =>
                    realtime.SendRealtimeNotificationAsync(item.UserId, new NotificationDto
                    {
                        Id = item.Id, UserId = item.UserId, Title = item.Title,
                        Message = item.Message, Type = item.Type, DeepLink = item.DeepLink,
                        IsRead = item.IsRead, IsCritical = item.IsCritical, EventId = item.EventId,
                        DeduplicationKey = item.DeduplicationKey, CreatedAt = item.CreatedAt
                    }, token), cancellationToken);
            }

            if (NotificationDeliveryPolicy.ShouldSendEmail(item.Type))
            {
                await SendEmailAsync(message.Email, item, () => BusinessEmailTemplates.Create(
                    message.Content, message.FullName, message.Role, $"/app/notifications/{item.Id}",
                    options.Value.NormalizedSiteUrl), cancellationToken);
            }
        }
    }

    public Task SendAccountEmailAsync(User user, Notification item, CancellationToken cancellationToken) =>
        SendEmailAsync(user.Email, item, () => item.Type == "Welcome"
            ? EmailTemplates.Welcome(user.FullName, user.Email, user.Role, item.CreatedAt, options.Value.NormalizedSiteUrl)
            : EmailTemplates.PasswordUpdated(user.FullName, user.Email, item.CreatedAt,
                item.Type == "PasswordReset", options.Value.NormalizedSiteUrl), cancellationToken);

    private Task SendEmailAsync(string address, Notification item, Func<EmailContent> render, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(address)) return Task.CompletedTask;

        return TrySendAsync(item, "SMTP", token =>
        {
            var message = render();
            return email.SendEmailAsync(address, message.Subject, message.Html, $"email:{item.Id}", token);
        }, cancellationToken);
    }

    private async Task TrySendAsync(Notification item, string channel, Func<CancellationToken, Task> send,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await send(timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning("{Channel} failed for notification {NotificationId} ({ErrorType})",
                channel, item.Id, ex.GetType().Name);
        }
    }
}
