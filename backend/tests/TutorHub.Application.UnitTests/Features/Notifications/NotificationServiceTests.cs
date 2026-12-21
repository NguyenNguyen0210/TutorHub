using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Options;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Notifications;

public class NotificationServiceTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<IRealtimeNotifier> _notificationServiceMock = new();

    private readonly RecordingEmailSender _email = new();

    [Theory]
    [InlineData(UserRole.Student, "student")]
    [InlineData(UserRole.Tutor, "tutor")]
    public async Task WithdrawalLink_OpensTheRecipientsWallet(UserRole role, string workspace)
    {
        var user = new User { Id = Guid.NewGuid(), Role = role, Email = "user@example.org" };
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        var service = _email.CreateService(_dbContextMock.Object);
        var id = Guid.NewGuid();

        var result = await service.CreateAsync(
            new WithdrawalRequestedNotice(id, Guid.NewGuid(), user.Id, new MoneyDto(100_000m)), CancellationToken.None);

        result.Single().Item.DeepLink.Should().Be($"/{workspace}/wallet?tab=withdrawals&recordId={id}");
    }

    [Fact]
    public async Task RefundLink_UsesBookingOnlyWhenThereIsNoEnrollment()
    {
        var user = new User { Id = Guid.NewGuid(), Role = UserRole.Student, Email = "student@example.org" };
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        var service = _email.CreateService(_dbContextMock.Object);
        var bookingId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var amount = new MoneyDto(100_000m);

        var excess = await service.CreateAsync(new RefundCompletedNotice(Guid.Empty, user.Id, amount, Guid.NewGuid())
            { BookingId = bookingId }, CancellationToken.None);
        var tuition = await service.CreateAsync(new RefundCompletedNotice(enrollmentId, user.Id, amount, Guid.NewGuid())
            { BookingId = bookingId }, CancellationToken.None);

        excess.Single().Item.DeepLink.Should().Be($"/student/wallet?tab=payments&bookingId={bookingId}");
        tuition.Single().Item.DeepLink.Should().Be($"/student/enrollments/{enrollmentId}");
    }

    [Fact]
    public async Task DeliveryFailure_DoesNotBlockOtherChannelsOrRecipients()
    {
        var student = new User { Id = Guid.NewGuid(), Email = "student@example.com", Role = UserRole.Student };
        var tutor = new User { Id = Guid.NewGuid(), Email = "tutor@example.com", Role = UserRole.Tutor };
        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { student, tutor }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _notificationServiceMock.Setup(r => r.SendRealtimeNotificationAsync(student.Id, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());
        var smtp = new Mock<IEmailSender>();
        smtp.Setup(e => e.SendEmailAsync(student.Email, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        var service = new NotificationService(_dbContextMock.Object, smtp.Object, StubClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "https://test.local" }),
            NullLogger<NotificationService>.Instance, _notificationServiceMock.Object);
        var start = StubClock.Instance.UtcNow.AddDays(2);
        var messages = await service.CreateAsync(new SessionScheduledNotice(Guid.NewGuid(), Guid.NewGuid(), student.Id, tutor.Id,
            start, start.AddHours(1)), CancellationToken.None);

        notifications.Should().HaveCount(2);
        smtp.Invocations.Should().BeEmpty();
        _notificationServiceMock.Invocations.Should().BeEmpty();
        await service.SendAsync(messages, CancellationToken.None);
        smtp.Invocations.Should().HaveCount(2);
        smtp.Verify(e => e.SendEmailAsync(tutor.Email, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.Is<CancellationToken>(token => token.CanBeCanceled)), Times.Once);
        _notificationServiceMock.Verify(r => r.SendRealtimeNotificationAsync(tutor.Id, It.IsAny<NotificationDto>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_TutorApplicationSubmittedEvent_InsertsNotificationsForAdmins()
    {
        // Arrange
        var adminUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "admin@tutorhub.com",
            FullName = "Admin User",
            Role = UserRole.Admin
        };

        var users = new List<User> { adminUser };
        var notifications = new List<Notification>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new TutorApplicationSubmittedNotice(
            ApplicationId: Guid.NewGuid(),
            TutorUserId: Guid.NewGuid()
        );

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert
        notifications.Should().HaveCount(1);
        notifications[0].UserId.Should().Be(adminUser.Id);
        notifications[0].Type.Should().Be(NotificationTypes.TutorApplicationSubmitted);
        notifications[0].DeepLink.Should().Be($"/admin/tutor-applications?applicationId={domainEvent.ApplicationId}");
        notifications[0].DeduplicationKey.Should().Be($"event:{domainEvent.EventId}");

        _email.Sent.Should().HaveCount(1);
        _email.Sent.First().ToEmail.Should().Be("admin@tutorhub.com");
        _email.Sent.First().Subject.Should().Contain("hồ sơ gia sư");
        _email.Sent.First().Body.Should().Contain("<html lang=\"vi\">");
        _email.Sent.First().Body.Should().Contain($"https://test.tutorhub.local/app/notifications/{notifications[0].Id}");
    }

    [Fact]
    public async Task Handle_WhenNotificationAlreadyExists_IsIdempotentAndSkipsProcessing()
    {
        // Arrange
        var existingEventId = Guid.NewGuid();
        var adminUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "admin@tutorhub.com",
            FullName = "Admin User",
            Role = UserRole.Admin
        };
        var users = new List<User> { adminUser };
        var notifications = new List<Notification>
        {
            new() { Id = Guid.NewGuid(), EventId = existingEventId, UserId = adminUser.Id, Title = "Old", Message = "Old", Type = NotificationTypes.TutorApplicationSubmitted, DeduplicationKey = $"event:{existingEventId}" }
        };

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new TutorApplicationSubmittedNotice(
            ApplicationId: Guid.NewGuid(),
            TutorUserId: Guid.NewGuid()
        ) { EventId = existingEventId };

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert (Note: Deduplication prevents double notification)
        notifications.Should().HaveCount(1);
        _email.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ActivationEvents_SendsOneConsolidatedNotificationToStudent_AndOneToTutor()
    {
        // Arrange
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "student@example.com",
            FullName = "Student User",
            Role = UserRole.Student
        };

        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "tutor@example.com",
            FullName = "Tutor User",
            Role = UserRole.Tutor
        };

        var users = new List<User> { studentUser, tutorUser };
        var notifications = new List<Notification>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var enrollmentId = Guid.NewGuid();
        var paymentEvent = new PaymentSucceededNotice(
            BookingId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(900_000m),
            EnrollmentId: enrollmentId);

        var activationEvent = new EnrollmentActivatedNotice(
            EnrollmentId: enrollmentId,
            StudentId: Guid.NewGuid(),
            TutorId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id
        );

        // Act
        var payment = await service.CreateAsync(paymentEvent, CancellationToken.None);
        var activation = await service.CreateAsync(activationEvent, CancellationToken.None);
        payment.Single().Item.DeepLink.Should().Be($"/student/enrollments/{enrollmentId}");
        activation.Single().Item.DeepLink.Should().Be($"/tutor/enrollments/{enrollmentId}");
        await service.SendAsync([.. payment, .. activation], CancellationToken.None);

        // Assert: Student receives exactly 1 consolidated notification + 1 email (from PaymentSucceededNotice),
        // and Tutor receives exactly 1 activation notification + 1 email (from EnrollmentActivatedNotice).
        notifications.Where(n => n.UserId == studentUser.Id).Should().ContainSingle()
            .Which.Type.Should().Be(NotificationTypes.PaymentSucceeded);
        notifications.Where(n => n.UserId == tutorUser.Id).Should().ContainSingle()
            .Which.Type.Should().Be(NotificationTypes.EnrollmentActivated);

        _email.Sent.Where(e => e.ToEmail == "student@example.com").Should().ContainSingle();
        _email.Sent.Where(e => e.ToEmail == "tutor@example.com").Should().ContainSingle();
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("rescheduled")]
    [InlineData("already-started")]
    public async Task Handle_SessionReminderDueEvent_SkipsStaleReminder(string reason)
    {
        var now = StubClock.Instance.UtcNow;
        var originalStart = now.AddHours(24);
        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = Guid.NewGuid(), SessionNumber = 1 };
        if (reason == "cancelled")
        {
            session.Schedule(originalStart, originalStart.AddHours(1), now);
            session.Cancel("Changed mind", now);
        }
        else if (reason == "rescheduled")
        {
            session.Schedule(originalStart.AddDays(1), originalStart.AddDays(1).AddHours(1), now);
        }
        else
        {
            session.Schedule(now.AddMinutes(-5), now.AddMinutes(55), now.AddDays(-1));
        }

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var reminderStart = reason == "already-started" ? now.AddMinutes(-5) : originalStart;
        var messages = await service.CreateAsync(new SessionReminderDueNotice(
            session.Id, session.EnrollmentId, Guid.NewGuid(), Guid.NewGuid(), reminderStart), CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Should().BeEmpty();
        _email.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ReportResolvedEvent_WhenWarningIssued_InsertsNotificationForReportedUser()
    {
        // Arrange
        var reportedUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "reported@example.com",
            FullName = "Reported User"
        };
        var reportedUserId = reportedUser.Id;
        var reporterUserId = Guid.NewGuid();
        var reportId = Guid.NewGuid();

        var users = new List<User> { reportedUser, new User { Id = reporterUserId, Email = "reporter@example.com", FullName = "Reporter" } };
        var notifications = new List<Notification>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new ReportResolvedNotice(
            ReportId: reportId,
            ReportedUserId: reportedUserId,
            ReporterUserId: reporterUserId,
            Decision: "WarningIssued",
            Resolution: "Violation of code of conduct"
        );

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert
        notifications.Should().HaveCount(2);
        var warning = notifications.Single(n => n.UserId == reportedUserId);
        warning.Title.Should().Be("Cảnh báo từ TutorHub");
        warning.Message.Should().Contain("Violation of code of conduct");
        warning.DeepLink.Should().BeEmpty(); // The target cannot read the reporter's private report.
        notifications.Single(n => n.UserId == reporterUserId).DeepLink.Should().Be($"/app/reports?reportId={reportId}");
    }

    [Theory]
    [InlineData("Dismissed")]
    [InlineData("SuspendUser")]
    [InlineData("BanUser")]
    [InlineData("RemoveContent")]
    public async Task Handle_ReportResolved_NotifiesReporterForEveryDecision(string decision)
    {
        var reporter = new User { Id = Guid.NewGuid(), Email = "reporter@example.com", FullName = "Reporter" };
        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { reporter }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        var service = _email.CreateService(_dbContextMock.Object);
        var domainEvent = new ReportResolvedNotice(Guid.NewGuid(), Guid.Empty, reporter.Id, decision, "Resolution text");
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);
        notifications.Should().ContainSingle().Which.DeepLink.Should().Be($"/app/reports?reportId={domainEvent.ReportId}");
        notifications.Single().UserId.Should().Be(reporter.Id);
    }

    [Fact]
    public async Task Handle_RefundEvents_ForInstantWalletRefund_SendsOnlyCompletedNotificationAndEmail()
    {
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "student-refund@example.com",
            FullName = "Student Refund",
            Role = UserRole.Student
        };
        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.StudentRefund,
            Amount = 300_000m,
            Status = TransactionStatus.Succeeded,
            SettlementRequired = false
        };

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { studentUser }).Object);
        _dbContextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var enrollmentId = Guid.NewGuid();
        var messages = await service.CreateAsync(new RefundCompletedNotice(
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(300_000m),
            TransactionId: refundTx.Id), CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Should().ContainSingle()
            .Which.Type.Should().Be(NotificationTypes.RefundCompleted);
        _email.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_RefundCreatedEvent_WhenExternalSettlementPending_StillSendsInitiatedNotificationAndEmail()
    {
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "student-pending-refund@example.com",
            FullName = "Student Pending Refund",
            Role = UserRole.Student
        };
        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.StudentRefund,
            Amount = 300_000m,
            Status = TransactionStatus.Pending,
            SettlementRequired = true
        };

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { studentUser }).Object);
        _dbContextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var messages = await service.CreateAsync(new RefundCreatedNotice(
            EnrollmentId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(300_000m),
            TransactionId: refundTx.Id), CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Should().ContainSingle()
            .Which.Type.Should().Be(NotificationTypes.RefundCreated);
        _email.Sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData("reported")]
    [InlineData("completed")]
    [InlineData("blocked")]
    [InlineData("expired")]
    [InlineData("active-dispute")]
    public async Task Handle_GracePeriodClosingSoonEvent_SkipsWhenSessionNoLongerEligible(string reason)
    {
        var now = StubClock.Instance.UtcNow;
        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = Guid.NewGuid(), SessionNumber = 1 };
        session.Schedule(now.AddHours(-11), now.AddHours(-10), now.AddDays(-1));
        session.TryStartGracePeriod(now.AddHours(-10), TimeSpan.FromHours(12));

        var disputes = new List<Dispute>();
        if (reason == "reported")
        {
            session.ReportIssue(Guid.NewGuid(), "Quality", "Issue reported", now);
        }
        else if (reason == "completed")
        {
            session.AutoComplete(now);
        }
        else if (reason == "blocked")
        {
            session.BlockPayout("Escrow shortfall", now);
        }
        else if (reason == "expired")
        {
            var expiredSession = new Session { Id = session.Id, EnrollmentId = session.EnrollmentId, SessionNumber = 1 };
            expiredSession.Schedule(now.AddHours(-14), now.AddHours(-13), now.AddDays(-1));
            expiredSession.TryStartGracePeriod(now.AddHours(-13), TimeSpan.FromHours(12));
            session = expiredSession;
        }
        else if (reason == "active-dispute")
        {
            disputes.Add(new Dispute
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                InitiatorUserId = Guid.NewGuid(),
                RespondentUserId = Guid.NewGuid(),
                Reason = DisputeReason.Other,
                Description = "Open dispute"
            });
        }

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var messages = await service.CreateAsync(new GracePeriodClosingSoonNotice(
            session.Id, session.EnrollmentId, Guid.NewGuid(), Guid.NewGuid(), 1, session.GracePeriodEndsAt ?? now.AddHours(2)),
            CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Should().BeEmpty();
        _email.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_SessionCompletedEvent_UsesPassiveAcceptanceCopy_NotMutualConfirmation()
    {
        var student = new User { Id = Guid.NewGuid(), Email = "student-complete@example.com", FullName = "Student", Role = UserRole.Student };
        var tutor = new User { Id = Guid.NewGuid(), Email = "tutor-complete@example.com", FullName = "Tutor", Role = UserRole.Tutor };
        var notifications = new List<Notification>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { student, tutor }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var messages = await service.CreateAsync(new SessionCompletedNotice(
            Guid.NewGuid(), Guid.NewGuid(), student.Id, tutor.Id, new MoneyDto(300_000m)), CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Should().HaveCount(2);
        notifications.Should().OnlyContain(n =>
            n.Message.Contains("12 giờ", StringComparison.OrdinalIgnoreCase) &&
            !n.Message.Contains("xác nhận từ hai bên", StringComparison.OrdinalIgnoreCase) &&
            !n.Message.Contains("confirmed by both parties", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(NotificationTypes.StudentTopUpConfirmed, true, true)]
    [InlineData(NotificationTypes.StudentTopUpRejected, true, true)]
    [InlineData(NotificationTypes.StudentWithdrawalCompleted, true, true)]
    [InlineData(NotificationTypes.StudentWithdrawalFailed, true, true)]
    [InlineData(NotificationTypes.ReportResolved, true, false)]
    [InlineData("StudentWalletPaymentSucceeded", false, false)]
    public void NotificationDeliveryPolicy_MatchesLesson82Matrix(
        string eventType,
        bool expectedEmail,
        bool expectedCritical)
    {
        NotificationDeliveryPolicy.ShouldSendEmail(eventType).Should().Be(expectedEmail);
        NotificationDeliveryPolicy.IsCriticalNotification(eventType).Should().Be(expectedCritical);
    }
}
