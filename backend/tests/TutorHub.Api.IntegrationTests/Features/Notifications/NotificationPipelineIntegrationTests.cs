using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Notifications.EventHandlers;
using TutorHub.Application.Features.Notifications.GetMyNotifications;
using TutorHub.Application.Features.Notifications.MarkAllNotificationsAsRead;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class NotificationPipelineIntegrationTests : IntegrationTestBase
{
    public NotificationPipelineIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private NotificationWriter CreateWriter() => new(
        Db,
        StubIntegrationClock.Instance,
        Options.Create(new EmailOptions { SiteUrl = "http://localhost:5173" }),
        NullLogger<NotificationWriter>.Instance);

    private async Task<User> SeedActiveUserAsync(UserRole role, string prefix)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"{prefix}-{Guid.NewGuid():N}@test.local",
            PasswordHash = "hash",
            FullName = $"{prefix} User",
            Role = role,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task SameTimestamp_UsesLegacyCursorAndVisitsEachNotificationOnce()
    {
        var user = await SeedActiveUserAsync(UserRole.Student, "cursor");
        SetCurrentUser(user.Id, user.Role);
        var time = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var ids = Enumerable.Range(1, 3).Select(i => Guid.Parse($"00000000-0000-0000-0000-{i:D12}")).ToArray();
        foreach (var id in ids)
            Db.Notifications.Add(new Notification
            {
                Id = id, UserId = user.Id, DeduplicationKey = id.ToString(), Title = "Notice", Message = "Same timestamp",
                Type = BusinessEventTypes.PaymentSucceeded, CreatedAt = time
            });
        await Db.SaveChangesAsync();

        var first = await SendAsync(new GetMyNotificationsQuery(PageSize: 2));
        const string legacy = "NjM4NzEyODY0MDAwMDAwMDAwXzAwMDAwMDAwLTAwMDAtMDAwMC0wMDAwLTAwMDAwMDAwMDAwMg==";
        first.NextCursor.Should().Be(legacy);
        var second = await SendAsync(new GetMyNotificationsQuery(Cursor: legacy, PageSize: 2));
        first.Items.Concat(second.Items).Select(n => n.Id).Should().Equal(ids.Reverse());
        second.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task MarkAllNotificationsAsRead_ExecutesUpdateInPostgreSQL_AndOnlyTouchesCurrentUsersUnread()
    {
        var userA = await SeedActiveUserAsync(UserRole.Student, "notif-a");
        var userB = await SeedActiveUserAsync(UserRole.Student, "notif-b");
        var originalReadAt = DateTime.UtcNow.AddDays(-1);

        var aUnread1 = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "Unread 1",
            Message = "Message 1",
            Type = BusinessEventTypes.PaymentSucceeded,
            CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        var aUnread2 = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "Unread 2",
            Message = "Message 2",
            Type = BusinessEventTypes.SessionScheduled,
            CreatedAt = DateTime.UtcNow.AddMinutes(-5)
        };
        var aAlreadyRead = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "Read",
            Message = "Already read",
            Type = BusinessEventTypes.SessionCompleted,
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };
        aAlreadyRead.MarkAsRead(originalReadAt);
        var bUnread = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userB.Id,
            Title = "Other user",
            Message = "Should remain unread",
            Type = BusinessEventTypes.PaymentSucceeded,
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };

        Db.Notifications.AddRange(aUnread1, aUnread2, aAlreadyRead, bUnread);
        await Db.SaveChangesAsync();

        SetCurrentUser(userA.Id, UserRole.Student);
        var updatedCount = await SendAsync(new MarkAllNotificationsAsReadCommand());

        updatedCount.Should().Be(2);

        var persisted = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userA.Id || n.UserId == userB.Id)
            .ToDictionaryAsync(n => n.Id);

        persisted[aUnread1.Id].IsRead.Should().BeTrue();
        persisted[aUnread1.Id].ReadAt.Should().NotBeNull();
        persisted[aUnread2.Id].IsRead.Should().BeTrue();
        persisted[aUnread2.Id].ReadAt.Should().NotBeNull();
        persisted[aAlreadyRead.Id].IsRead.Should().BeTrue();
        persisted[aAlreadyRead.Id].ReadAt.Should().BeCloseTo(originalReadAt, TimeSpan.FromSeconds(1));
        persisted[bUnread.Id].IsRead.Should().BeFalse();
        persisted[bUnread.Id].ReadAt.Should().BeNull();
    }

    [Fact]
    public async Task NotificationWriter_PartialDedup_SkipsExistingRecipientAndInsertsMissingRecipient()
    {
        var reporter = await SeedActiveUserAsync(UserRole.Student, "reporter");
        var reported = await SeedActiveUserAsync(UserRole.Tutor, "reported");
        var domainEvent = new ReportResolvedEvent(
            ReportId: Guid.NewGuid(),
            ReportedUserId: reported.Id,
            ReporterUserId: reporter.Id,
            Decision: "WarningIssued",
            Resolution: "Vi phạm quy định lớp học");

        // Pre-seed only reporter's notification to simulate partial delivery before retry
        Db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            UserId = reporter.Id,
            Title = "Báo cáo đã được xử lý",
            Message = "Existing",
            Type = domainEvent.EventType,
            EventId = domainEvent.EventId,
            DeduplicationKey = NotificationIdentity.ForEvent(domainEvent),
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        });
        await Db.SaveChangesAsync();

        var handler = new DisputeNotificationHandler(CreateWriter());
        await handler.Handle(domainEvent, CancellationToken.None);

        var notifications = await Db.Notifications.AsNoTracking()
            .Where(n => n.DeduplicationKey == NotificationIdentity.ForEvent(domainEvent))
            .ToListAsync();
        notifications.Should().HaveCount(2);
        notifications.Should().ContainSingle(n => n.UserId == reporter.Id);
        notifications.Should().ContainSingle(n => n.UserId == reported.Id);

        var deliveries = await Db.EmailDeliveries.AsNoTracking()
            .Where(e => e.UserId == reporter.Id || e.UserId == reported.Id)
            .ToListAsync();
        deliveries.Should().ContainSingle(e => e.UserId == reported.Id);
    }

    [Fact]
    public async Task ReportCreatedEvent_UsesEmptyDeepLinkForReportedUser_WithoutAdminRouteLeak()
    {
        var reporter = await SeedActiveUserAsync(UserRole.Student, "rep-created");
        var target = await SeedActiveUserAsync(UserRole.Tutor, "target");
        var domainEvent = new ReportCreatedEvent(
            ReportId: Guid.NewGuid(),
            ReporterUserId: reporter.Id,
            TargetUserId: target.Id,
            Reason: "Spam");

        var handler = new DisputeNotificationHandler(CreateWriter());
        await handler.Handle(domainEvent, CancellationToken.None);

        var notification = await Db.Notifications.AsNoTracking()
            .SingleAsync(n => n.UserId == target.Id && n.EventId == domainEvent.EventId);
        notification.DeepLink.Should().BeEmpty();
        notification.DeepLink.Should().NotContain("/admin/reports");
    }

    [Fact]
    public async Task ReportResolvedEvent_WarningIssued_DistinguishesReporterAndWarnedUserAndUsesNotificationCta()
    {
        var reporter = await SeedActiveUserAsync(UserRole.Student, "rep-ok");
        var reported = await SeedActiveUserAsync(UserRole.Tutor, "warned");
        var reportId = Guid.NewGuid();
        var domainEvent = new ReportResolvedEvent(
            ReportId: reportId,
            ReportedUserId: reported.Id,
            ReporterUserId: reporter.Id,
            Decision: "WarningIssued",
            Resolution: "Nhắc nhở tuân thủ nội quy");

        var handler = new DisputeNotificationHandler(CreateWriter());
        await handler.Handle(domainEvent, CancellationToken.None);

        var notifications = await Db.Notifications.AsNoTracking()
            .Where(n => n.EventId == domainEvent.EventId)
            .ToDictionaryAsync(n => n.UserId);

        notifications.Should().HaveCount(2);

        var reporterNotif = notifications[reporter.Id];
        reporterNotif.IsCritical.Should().BeFalse();
        reporterNotif.DeepLink.Should().Be($"/app/reports?reportId={reportId}");
        reporterNotif.Title.Should().Be("Báo cáo đã được xử lý");

        var warnedNotif = notifications[reported.Id];
        warnedNotif.IsCritical.Should().BeTrue();
        warnedNotif.DeepLink.Should().BeEmpty();
        warnedNotif.Title.Should().Be("Cảnh báo từ TutorHub");
        warnedNotif.Message.Should().Contain("Nhắc nhở tuân thủ nội quy");
        warnedNotif.Message.Should().NotContain(reporter.FullName);
        warnedNotif.Message.Should().NotContain(reporter.Email);

        var deliveries = await Db.EmailDeliveries.AsNoTracking()
            .Where(e => e.NotificationId == reporterNotif.Id || e.NotificationId == warnedNotif.Id)
            .ToDictionaryAsync(e => e.UserId);

        deliveries[reporter.Id].Body.Should().Contain($"http://localhost:5173/app/notifications/{reporterNotif.Id}");
        deliveries[reported.Id].Body.Should().Contain($"http://localhost:5173/app/notifications/{warnedNotif.Id}");
    }
}
