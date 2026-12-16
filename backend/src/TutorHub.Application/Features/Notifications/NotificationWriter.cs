using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed record NotificationRecipient(
    Guid UserId,
    string Title,
    string Message,
    string? DeepLinkOverride = null,
    bool? IsCriticalOverride = null);

public sealed class NotificationWriter(
    IAppDbContext dbContext,
    IClock clock,
    IOptions<EmailOptions> emailOptions,
    ILogger<NotificationWriter> logger,
    INotificationService? notificationService = null)
{
    public async Task WriteAsync(
        IBusinessEvent domainEvent,
        IEnumerable<NotificationRecipient> recipients,
        string defaultDeepLink = "",
        CancellationToken cancellationToken = default)
    {
        var recipientList = recipients
            .Where(r => r.UserId != Guid.Empty)
            .DistinctBy(r => r.UserId)
            .ToList();

        if (recipientList.Count == 0)
        {
            return;
        }

        var userIds = recipientList.Select(r => r.UserId).ToList();
        var users = await dbContext.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id) && u.Status == AccountStatus.Active)
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        if (users.Count == 0)
        {
            return;
        }

        var deduplicationKey = NotificationIdentity.ForEvent(domainEvent);
        var activeUserIds = users.Keys.ToList();
        var existingUserIds = (await dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.Type == domainEvent.EventType &&
                        n.DeduplicationKey == deduplicationKey &&
                        activeUserIds.Contains(n.UserId))
            .Select(n => n.UserId)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var now = clock.UtcNow;
        var isCriticalDefault = NotificationDeliveryPolicy.IsCriticalNotification(domainEvent.EventType);
        var shouldSendEmail = NotificationDeliveryPolicy.ShouldSendEmail(domainEvent.EventType);
        var siteUrl = emailOptions.Value.NormalizedSiteUrl;

        var notificationsToInsert = new List<Notification>();
        var emailDeliveriesToInsert = new List<EmailDelivery>();

        foreach (var recipient in recipientList)
        {
            if (!users.TryGetValue(recipient.UserId, out var user))
            {
                continue;
            }

            if (existingUserIds.Contains(recipient.UserId))
            {
                continue;
            }

            var notificationId = Guid.NewGuid();
            var deepLink = ResolveDeepLink(
                domainEvent,
                user.Role,
                recipient.DeepLinkOverride ?? defaultDeepLink);

            var notification = new Notification
            {
                Id = notificationId,
                UserId = recipient.UserId,
                Title = recipient.Title,
                Message = recipient.Message,
                Type = domainEvent.EventType,
                DeepLink = deepLink,
                IsCritical = recipient.IsCriticalOverride ?? isCriticalDefault,
                EventId = domainEvent.EventId,
                DeduplicationKey = deduplicationKey,
                CreatedAt = now
            };

            notificationsToInsert.Add(notification);

            if (shouldSendEmail && !string.IsNullOrWhiteSpace(user.Email))
            {
                var emailContent = BusinessEmailTemplates.Create(
                    domainEvent,
                    user.FullName,
                    user.Role,
                    $"/app/notifications/{notificationId}",
                    siteUrl);

                emailDeliveriesToInsert.Add(new EmailDelivery
                {
                    Id = Guid.NewGuid(),
                    NotificationId = notificationId,
                    Notification = notification,
                    UserId = recipient.UserId,
                    ToEmail = user.Email,
                    Subject = emailContent.Subject,
                    Body = emailContent.Html,
                    Status = EmailDeliveryStatus.Pending,
                    CreatedAt = now
                });
            }
        }

        if (notificationsToInsert.Count == 0)
        {
            return;
        }

        dbContext.Notifications.AddRange(notificationsToInsert);
        dbContext.EmailDeliveries.AddRange(emailDeliveriesToInsert);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.NotificationsDedupIndex))
        {
            var persistedUserIds = (await dbContext.Notifications
                .AsNoTracking()
                .Where(n => n.Type == domainEvent.EventType &&
                            n.DeduplicationKey == deduplicationKey &&
                            activeUserIds.Contains(n.UserId))
                .Select(n => n.UserId)
                .ToListAsync(cancellationToken))
                .ToHashSet();

            if (activeUserIds.All(persistedUserIds.Contains))
            {
                logger.LogInformation(
                    "Concurrent duplicate notification delivery ignored for EventId {EventId} ({EventType})",
                    domainEvent.EventId,
                    domainEvent.EventType);
                return;
            }

            throw;
        }

        // Best-effort Realtime Push (SignalR failure never rolls back the committed state)
        foreach (var notif in notificationsToInsert)
        {
            try
            {
                if (notificationService != null)
                {
                    var dto = new NotificationDto
                    {
                        Id = notif.Id,
                        UserId = notif.UserId,
                        Title = notif.Title,
                        Message = notif.Message,
                        Type = notif.Type,
                        DeepLink = notif.DeepLink,
                        IsRead = notif.IsRead,
                        IsCritical = notif.IsCritical,
                        EventId = notif.EventId,
                        DeduplicationKey = notif.DeduplicationKey,
                        CreatedAt = notif.CreatedAt
                    };

                    await notificationService.SendRealtimeNotificationAsync(notif.UserId, dto, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Best-effort realtime push failed for user {UserId}", notif.UserId);
            }
        }
    }

    private static string ResolveDeepLink(IBusinessEvent domainEvent, UserRole recipientRole, string fallback)
    {
        return domainEvent switch
        {
            RefundCreatedEvent e when e.EnrollmentId == Guid.Empty && e.BookingId.HasValue
                => $"/student/wallet?tab=payments&bookingId={e.BookingId}",
            RefundCompletedEvent e when e.EnrollmentId == Guid.Empty && e.BookingId.HasValue
                => $"/student/wallet?tab=payments&bookingId={e.BookingId}",
            RefundFailedEvent e when e.EnrollmentId == Guid.Empty && e.BookingId.HasValue
                => $"/student/wallet?tab=payments&bookingId={e.BookingId}",
            StudentWalletPaymentSucceededEvent e => $"/student/wallet?tab=payments&bookingId={e.BookingId}",
            StudentTopUpConfirmedEvent e => $"/student/wallet?tab=topups&recordId={e.TopUpRequestId}",
            StudentTopUpRejectedEvent e => $"/student/wallet?tab=topups&recordId={e.TopUpRequestId}",
            StudentTopUpRequestedEvent e => $"/admin/student-wallets?tab=topups&recordId={e.TopUpRequestId}",
            StudentWithdrawalRequestedEvent e => $"/admin/student-wallets?tab=withdrawals&recordId={e.WithdrawalId}",
            StudentWithdrawalCompletedEvent e => $"/student/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            StudentWithdrawalFailedEvent e => $"/student/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            WithdrawalRequestedEvent e => $"/tutor/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            WithdrawalCompletedEvent e => $"/tutor/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            WithdrawalFailedEvent e => $"/tutor/wallet?tab=withdrawals&recordId={e.WithdrawalId}",
            EarningCreatedEvent e => NotificationRouteRegistry.Session(e.SessionId),
            TutorApplicationSubmittedEvent e => $"/admin/tutor-applications?applicationId={e.ApplicationId}",
            ReviewCreatedEvent e => $"/tutors/{e.TutorId}#danh-gia",
            DisputeCreatedEvent e => recipientRole == UserRole.Admin
                ? NotificationRouteRegistry.AdminDispute(e.DisputeId)
                : $"/app/disputes/{e.DisputeId}",
            DisputeResolvedEvent e => recipientRole == UserRole.Admin
                ? NotificationRouteRegistry.AdminDispute(e.DisputeId)
                : $"/app/disputes/{e.DisputeId}",
            _ => fallback
        };
    }
}
