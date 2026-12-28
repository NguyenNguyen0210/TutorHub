using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Notifications.GetMyNotifications;
using TutorHub.Application.Features.Notifications.MarkAllNotificationsAsRead;
using TutorHub.Application.Features.Sessions.CancelSession;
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

    private async Task<(User Student, User Tutor, Enrollment Enrollment)> SeedActiveEnrollmentAsync()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .SingleAsync(b => b.Id == bookingDto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        return (studentUser, tutorUser, enrollment);
    }

    [Fact]
    public async Task EnrollmentCancellation_CommitSendsAllNotifications_BothWithRefundAndWithoutRefund()
    {
        // Case 1: With refund -> Student receives RefundCompleted + EnrollmentCancelled; Tutor receives EnrollmentCancelled.
        var (student1, tutor1, enrollment1) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(student1.Id, UserRole.Student);
        await SendAsync(new CancelEnrollmentCommand(enrollment1.Id, "Hủy khóa học còn nguyên buổi chưa học"));

        var withRefund = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == student1.Id || n.UserId == tutor1.Id)
            .ToListAsync();
        withRefund.Where(n => n.UserId == student1.Id).Select(n => n.Type)
            .Should().BeEquivalentTo([NotificationTypes.RefundCompleted, NotificationTypes.EnrollmentCancelled]);
        withRefund.Where(n => n.UserId == tutor1.Id).Select(n => n.Type)
            .Should().Equal(NotificationTypes.EnrollmentCancelled);
        withRefund.Single(n => n.UserId == student1.Id && n.Type == NotificationTypes.RefundCompleted)
            .DeepLink.Should().Be($"/student/enrollments/{enrollment1.Id}");
        withRefund.Single(n => n.UserId == tutor1.Id)
            .DeepLink.Should().Be($"/tutor/enrollments/{enrollment1.Id}");

        Emails.Sent.Where(e => e.ToEmail == student1.Email).Should().HaveCount(2);
        Emails.Sent.Where(e => e.ToEmail == tutor1.Email).Should().ContainSingle();

        // Case 2: Without refund (all sessions already cancelled individually) -> only EnrollmentCancelled for Student & Tutor.
        var (student2, tutor2, enrollment2) = await SeedActiveEnrollmentAsync();
        var sessions2 = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == enrollment2.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();
        SetCurrentUser(student2.Id, UserRole.Student);
        foreach (var s in sessions2)
        {
            await SendAsync(new CancelSessionCommand(s.Id, $"Hủy riêng buổi #{s.SessionNumber}"));
        }

        var studentEmailsBefore = Emails.Sent.Count(e => e.ToEmail == student2.Email);
        var tutorEmailsBefore = Emails.Sent.Count(e => e.ToEmail == tutor2.Email);
        var refundsBefore = await Db.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == student2.Id && n.Type == NotificationTypes.RefundCompleted);

        await SendAsync(new CancelEnrollmentCommand(enrollment2.Id, "Đóng khóa học sau khi đã hủy toàn bộ buổi"));

        var refundsAfter = await Db.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == student2.Id && n.Type == NotificationTypes.RefundCompleted);
        refundsAfter.Should().Be(refundsBefore);

        var cancelledNotices = await Db.Notifications.AsNoTracking()
            .Where(n => (n.UserId == student2.Id || n.UserId == tutor2.Id) && n.Type == NotificationTypes.EnrollmentCancelled)
            .ToListAsync();
        cancelledNotices.Select(n => n.UserId).Should().BeEquivalentTo([student2.Id, tutor2.Id]);
        Emails.Sent.Count(e => e.ToEmail == student2.Email).Should().Be(studentEmailsBefore + 1);
        Emails.Sent.Count(e => e.ToEmail == tutor2.Email).Should().Be(tutorEmailsBefore + 1);
    }

    [Fact]
    public async Task EnrollmentCancellation_RollbackOnFailure_PersistsAndSendsNoNotifications()
    {
        var (student, tutor, enrollment) = await SeedActiveEnrollmentAsync();

        // Simulate insufficient escrow to force rollback inside CancelEnrollment transaction.
        await Db.Wallets
            .Where(w => w.UserId == tutor.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.PendingBalance, 100_000m));
        Db.ChangeTracker.Clear();

        SetCurrentUser(student.Id, UserRole.Student);
        await FluentActions.Awaiting(() => SendAsync(
                new CancelEnrollmentCommand(enrollment.Id, "Kiểm tra rollback không tạo hoặc gửi thông báo")))
            .Should().ThrowAsync<InvalidOperationException>();

        (await Db.Notifications.AsNoTracking()
            .AnyAsync(n => n.UserId == student.Id || n.UserId == tutor.Id)).Should().BeFalse();
        Emails.Sent.Should().NotContain(e => e.ToEmail == student.Email || e.ToEmail == tutor.Email);
    }
}
