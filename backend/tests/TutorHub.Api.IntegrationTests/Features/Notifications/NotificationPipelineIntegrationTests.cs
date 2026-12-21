using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Notifications.GetMyNotifications;
using TutorHub.Application.Features.Notifications.MarkAllNotificationsAsRead;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class NotificationPipelineIntegrationTests : IntegrationTestBase
{
    public NotificationPipelineIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private async Task NotifyAsync(ReportResolvedNotice notice)
    {
        var service = Scope.ServiceProvider.GetRequiredService<NotificationService>();
        var messages = await service.CreateAsync(notice, CancellationToken.None);
        await Db.SaveChangesAsync();
        await service.SendAsync(messages, CancellationToken.None);
    }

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
                Type = NotificationTypes.PaymentSucceeded, CreatedAt = time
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
            Type = NotificationTypes.PaymentSucceeded,
            CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        var aUnread2 = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "Unread 2",
            Message = "Message 2",
            Type = NotificationTypes.SessionScheduled,
            CreatedAt = DateTime.UtcNow.AddMinutes(-5)
        };
        var aAlreadyRead = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "Read",
            Message = "Already read",
            Type = NotificationTypes.SessionCompleted,
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };
        aAlreadyRead.MarkAsRead(originalReadAt);
        var bUnread = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userB.Id,
            Title = "Other user",
            Message = "Should remain unread",
            Type = NotificationTypes.PaymentSucceeded,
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
    public async Task SameNoticeBeforeSave_IsCreatedAndDeliveredOnce()
    {
        var user = await SeedActiveUserAsync(UserRole.Student, "same-notice");
        var service = Scope.ServiceProvider.GetRequiredService<NotificationService>();
        var notice = new ReportCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), user.Id, "Spam");

        var first = await service.CreateAsync(notice, CancellationToken.None);
        var duplicate = await service.CreateAsync(notice, CancellationToken.None);

        first.Should().ContainSingle();
        duplicate.Should().BeEmpty();
        Emails.Sent.Should().NotContain(e => e.ToEmail == user.Email);
        await Db.SaveChangesAsync();
        await service.SendAsync(first, CancellationToken.None);

        (await Db.Notifications.CountAsync(n => n.EventId == notice.EventId)).Should().Be(1);
        Emails.Sent.Should().ContainSingle(e => e.ToEmail == user.Email);
    }

    [Fact]
    public async Task ServiceReusedAfterRollback_OnlySendsCommittedMessages()
    {
        var first = await SeedActiveUserAsync(UserRole.Student, "rolled-back");
        var second = await SeedActiveUserAsync(UserRole.Tutor, "committed");
        var service = Scope.ServiceProvider.GetRequiredService<NotificationService>();
        var cancelled = new ReportCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), first.Id, "Spam");

        await using (var transaction = await Db.Database.BeginTransactionAsync())
        {
            await service.CreateAsync(cancelled, CancellationToken.None);
            await Db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        Db.ChangeTracker.Clear();

        var committed = new ReportCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), second.Id, "Spam");
        var messages = await service.CreateAsync(committed, CancellationToken.None);
        await Db.SaveChangesAsync();
        await service.SendAsync(messages, CancellationToken.None);

        (await Db.Notifications.AnyAsync(n => n.EventId == cancelled.EventId)).Should().BeFalse();
        (await Db.Notifications.CountAsync(n => n.EventId == committed.EventId)).Should().Be(1);
        Emails.Sent.Should().NotContain(e => e.ToEmail == first.Email);
        Emails.Sent.Should().ContainSingle(e => e.ToEmail == second.Email);
    }

    [Fact]
    public async Task NotificationService_PartialDedup_SkipsExistingRecipientAndInsertsMissingRecipient()
    {
        var reporter = await SeedActiveUserAsync(UserRole.Student, "reporter");
        var reported = await SeedActiveUserAsync(UserRole.Tutor, "reported");
        var domainEvent = new ReportResolvedNotice(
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

        await NotifyAsync(domainEvent);

        var notifications = await Db.Notifications.AsNoTracking()
            .Where(n => n.DeduplicationKey == NotificationIdentity.ForEvent(domainEvent))
            .ToListAsync();
        notifications.Should().HaveCount(2);
        notifications.Should().ContainSingle(n => n.UserId == reporter.Id);
        notifications.Should().ContainSingle(n => n.UserId == reported.Id);

        Emails.Sent.Should().ContainSingle(e => e.ToEmail == reported.Email);
        Emails.Sent.Should().NotContain(e => e.ToEmail == reporter.Email);
    }

    [Fact]
    public async Task ReportCreatedEvent_UsesEmptyDeepLinkForReportedUser_WithoutAdminRouteLeak()
    {
        var reporter = await SeedActiveUserAsync(UserRole.Student, "rep-created");
        var target = await SeedActiveUserAsync(UserRole.Tutor, "target");
        var domainEvent = new ReportCreatedNotice(
            ReportId: Guid.NewGuid(),
            ReporterUserId: reporter.Id,
            TargetUserId: target.Id,
            Reason: "Spam");

        var service = Scope.ServiceProvider.GetRequiredService<NotificationService>();
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await Db.SaveChangesAsync();
        await service.SendAsync(messages, CancellationToken.None);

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
        var domainEvent = new ReportResolvedNotice(
            ReportId: reportId,
            ReportedUserId: reported.Id,
            ReporterUserId: reporter.Id,
            Decision: "WarningIssued",
            Resolution: "Nhắc nhở tuân thủ nội quy");

        await NotifyAsync(domainEvent);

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

        Emails.Sent.Single(e => e.ToEmail == reporter.Email).Body.Should().Contain($"/app/notifications/{reporterNotif.Id}");
        Emails.Sent.Single(e => e.ToEmail == reported.Email).Body.Should().Contain($"/app/notifications/{warnedNotif.Id}");
    }
}
