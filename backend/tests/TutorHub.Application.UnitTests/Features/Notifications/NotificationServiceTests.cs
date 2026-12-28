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

    private static readonly Guid DeepLinkEntityId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeepLinkSecondaryId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static IEnumerable<object[]> DeepLinkCases()
    {
        var id = DeepLinkEntityId;
        var bookingId = DeepLinkSecondaryId;

        yield return ["TutorApplicationSubmitted", UserRole.Admin, $"/admin/tutor-applications?applicationId={id}"];
        yield return ["TutorApplicationApproved", UserRole.Tutor, "/tutor/profile"];
        yield return ["TutorApplicationRejected", UserRole.Tutor, "/tutor/application"];
        yield return ["ReviewCreated", UserRole.Tutor, $"/tutors/{id}#danh-gia"];

        yield return ["PaymentSucceeded", UserRole.Student, $"/student/enrollments/{id}"];
        yield return ["EnrollmentActivated", UserRole.Tutor, $"/tutor/enrollments/{id}"];
        yield return ["EnrollmentCancelled", UserRole.Student, $"/student/enrollments/{id}"];
        yield return ["EnrollmentCancelled", UserRole.Tutor, $"/tutor/enrollments/{id}"];

        foreach (var role in new[] { UserRole.Student, UserRole.Tutor })
        {
            var ws = role == UserRole.Student ? "student" : "tutor";
            yield return ["SessionScheduled", role, $"/{ws}/sessions/{id}"];
            yield return ["SessionRescheduled", role, $"/{ws}/sessions/{id}"];
            yield return ["SessionCancelled", role, $"/{ws}/sessions/{id}"];
            yield return ["SessionReminderDue", role, $"/{ws}/sessions/{id}"];
            yield return ["GracePeriodStarted", role, $"/{ws}/sessions/{id}"];
            yield return ["SessionCompleted", role, $"/{ws}/sessions/{id}"];
        }

        yield return ["GracePeriodClosingSoon", UserRole.Student, $"/student/sessions/{id}"];
        yield return ["EarningCreated", UserRole.Tutor, $"/tutor/sessions/{id}"];

        yield return ["RefundCreated:Enrollment", UserRole.Student, $"/student/enrollments/{id}"];
        yield return ["RefundCreated:BookingOnly", UserRole.Student, $"/student/wallet?tab=payments&bookingId={bookingId}"];
        yield return ["RefundCreated:NoBooking", UserRole.Student, $"/student/enrollments/{Guid.Empty}"];
        yield return ["RefundCompleted:Enrollment", UserRole.Student, $"/student/enrollments/{id}"];
        yield return ["RefundCompleted:BookingOnly", UserRole.Student, $"/student/wallet?tab=payments&bookingId={bookingId}"];
        yield return ["RefundFailed:Enrollment", UserRole.Student, $"/student/enrollments/{id}"];
        yield return ["RefundFailed:BookingOnly", UserRole.Student, $"/student/wallet?tab=payments&bookingId={bookingId}"];

        foreach (var role in new[] { UserRole.Student, UserRole.Tutor })
        {
            var ws = role == UserRole.Student ? "student" : "tutor";
            yield return ["WithdrawalRequested", role, $"/{ws}/wallet?tab=withdrawals&recordId={id}"];
            yield return ["WithdrawalCompleted", role, $"/{ws}/wallet?tab=withdrawals&recordId={id}"];
            yield return ["WithdrawalFailed", role, $"/{ws}/wallet?tab=withdrawals&recordId={id}"];
        }

        yield return ["StudentTopUpConfirmed", UserRole.Student, $"/student/wallet?tab=topups&recordId={id}"];
        yield return ["StudentTopUpRejected", UserRole.Student, $"/student/wallet?tab=topups&recordId={id}"];
        yield return ["StudentWithdrawalCompleted", UserRole.Student, $"/student/wallet?tab=withdrawals&recordId={id}"];
        yield return ["StudentWithdrawalFailed", UserRole.Student, $"/student/wallet?tab=withdrawals&recordId={id}"];

        yield return ["DisputeCreated", UserRole.Student, $"/app/disputes/{id}"];
        yield return ["DisputeCreated", UserRole.Tutor, $"/app/disputes/{id}"];
        yield return ["DisputeCreated", UserRole.Admin, $"/admin/disputes/{id}"];
        yield return ["DisputeResolved", UserRole.Student, $"/app/disputes/{id}"];
        yield return ["DisputeResolved", UserRole.Tutor, $"/app/disputes/{id}"];
        yield return ["DisputeResolved", UserRole.Admin, $"/admin/disputes/{id}"];

        yield return ["ReportCreated", UserRole.Tutor, string.Empty];
    }

    [Theory]
    [MemberData(nameof(DeepLinkCases))]
    public async Task CreateAsync_ResolvesExpectedDeepLinkForEachNoticeAndRole(
        string scenario,
        UserRole recipientRole,
        string expectedDeepLink)
    {
        var now = StubClock.Instance.UtcNow;
        var recipient = new User
        {
            Id = Guid.NewGuid(),
            Email = "recipient@example.org",
            FullName = "Recipient",
            Role = recipientRole,
            Status = AccountStatus.Active
        };

        var id = DeepLinkEntityId;
        var bookingId = DeepLinkSecondaryId;
        var startAt = now.AddHours(24);
        var graceEndsAt = now.AddHours(2);
        var amount = new MoneyDto(100_000m);

        var scheduledSession = new Session { Id = id, EnrollmentId = Guid.NewGuid(), SessionNumber = 1 };
        scheduledSession.Schedule(startAt, startAt.AddHours(1), now);

        var graceSession = new Session { Id = id, EnrollmentId = Guid.NewGuid(), SessionNumber = 2 };
        graceSession.Schedule(now.AddHours(-11), now.AddHours(-10), now.AddDays(-1));
        graceSession.TryStartGracePeriod(now.AddHours(-10), TimeSpan.FromHours(12));
        var sessionList = scenario == "GracePeriodClosingSoon"
            ? new List<Session> { graceSession }
            : new List<Session> { scheduledSession };

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { recipient }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(sessionList).Object);
        _dbContextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);

        var service = _email.CreateService(_dbContextMock.Object);
        var ct = CancellationToken.None;

        var result = scenario switch
        {
            "TutorApplicationSubmitted" => await service.CreateAsync(new TutorApplicationSubmittedNotice(id, Guid.NewGuid()), ct),
            "TutorApplicationApproved" => await service.CreateAsync(new TutorApplicationApprovedNotice(id, recipient.Id, Guid.NewGuid()), ct),
            "TutorApplicationRejected" => await service.CreateAsync(new TutorApplicationRejectedNotice(id, recipient.Id, "Thiếu chứng chỉ"), ct),
            "ReviewCreated" => await service.CreateAsync(new ReviewCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), id, recipient.Id, Guid.NewGuid(), 5), ct),

            "PaymentSucceeded" => await service.CreateAsync(new PaymentSucceededNotice(bookingId, recipient.Id, amount, id), ct),
            "EnrollmentActivated" => await service.CreateAsync(new EnrollmentActivatedNotice(id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), recipient.Id), ct),
            "EnrollmentCancelled" => await service.CreateAsync(new EnrollmentCancelledNotice(id, recipient.Id, Guid.NewGuid(), Guid.NewGuid(), "Hủy lớp"), ct),

            "SessionScheduled" => await service.CreateAsync(new SessionScheduledNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), startAt, startAt.AddHours(1)), ct),
            "SessionRescheduled" => await service.CreateAsync(new SessionRescheduledNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), startAt, startAt.AddHours(1), startAt.AddDays(1), startAt.AddDays(1).AddHours(1)), ct),
            "SessionCancelled" => await service.CreateAsync(new SessionCancelledNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), "Bận việc"), ct),
            "SessionReminderDue" => await service.CreateAsync(new SessionReminderDueNotice(id, scheduledSession.EnrollmentId, recipient.Id, Guid.NewGuid(), startAt), ct),
            "GracePeriodStarted" => await service.CreateAsync(new GracePeriodStartedNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), graceEndsAt), ct),
            "GracePeriodClosingSoon" => await service.CreateAsync(new GracePeriodClosingSoonNotice(id, graceSession.EnrollmentId, recipient.Id, Guid.NewGuid(), 2, graceSession.GracePeriodEndsAt!.Value), ct),
            "SessionCompleted" => await service.CreateAsync(new SessionCompletedNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), amount), ct),
            "EarningCreated" => await service.CreateAsync(new EarningCreatedNotice(id, Guid.NewGuid(), recipient.Id, amount, new MoneyDto(10_000m), new MoneyDto(90_000m), Guid.NewGuid()), ct),

            "RefundCreated:Enrollment" => await service.CreateAsync(new RefundCreatedNotice(id, recipient.Id, amount, Guid.NewGuid()) { BookingId = bookingId }, ct),
            "RefundCreated:BookingOnly" => await service.CreateAsync(new RefundCreatedNotice(Guid.Empty, recipient.Id, amount, Guid.NewGuid()) { BookingId = bookingId }, ct),
            "RefundCreated:NoBooking" => await service.CreateAsync(new RefundCreatedNotice(Guid.Empty, recipient.Id, amount, Guid.NewGuid()), ct),
            "RefundCompleted:Enrollment" => await service.CreateAsync(new RefundCompletedNotice(id, recipient.Id, amount, Guid.NewGuid()) { BookingId = bookingId }, ct),
            "RefundCompleted:BookingOnly" => await service.CreateAsync(new RefundCompletedNotice(Guid.Empty, recipient.Id, amount, Guid.NewGuid()) { BookingId = bookingId }, ct),
            "RefundFailed:Enrollment" => await service.CreateAsync(new RefundFailedNotice(id, recipient.Id, amount, Guid.NewGuid(), "Lỗi cổng") { BookingId = bookingId }, ct),
            "RefundFailed:BookingOnly" => await service.CreateAsync(new RefundFailedNotice(Guid.Empty, recipient.Id, amount, Guid.NewGuid(), "Lỗi cổng") { BookingId = bookingId }, ct),

            "WithdrawalRequested" => await service.CreateAsync(new WithdrawalRequestedNotice(id, Guid.NewGuid(), recipient.Id, amount), ct),
            "WithdrawalCompleted" => await service.CreateAsync(new WithdrawalCompletedNotice(id, Guid.NewGuid(), recipient.Id, amount), ct),
            "WithdrawalFailed" => await service.CreateAsync(new WithdrawalFailedNotice(id, Guid.NewGuid(), recipient.Id, amount, "Sai STK"), ct),

            "StudentTopUpConfirmed" => await service.CreateAsync(new StudentTopUpConfirmedNotice(id, Guid.NewGuid(), recipient.Id, amount, Guid.NewGuid()), ct),
            "StudentTopUpRejected" => await service.CreateAsync(new StudentTopUpRejectedNotice(id, Guid.NewGuid(), recipient.Id, "Không khớp", Guid.NewGuid()), ct),
            "StudentWithdrawalCompleted" => await service.CreateAsync(new StudentWithdrawalCompletedNotice(id, Guid.NewGuid(), recipient.Id, amount, Guid.NewGuid()), ct),
            "StudentWithdrawalFailed" => await service.CreateAsync(new StudentWithdrawalFailedNotice(id, Guid.NewGuid(), recipient.Id, amount, "Từ chối", Guid.NewGuid()), ct),

            "DisputeCreated" => await service.CreateAsync(new DisputeCreatedNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid()), ct),
            "DisputeResolved" => await service.CreateAsync(new DisputeResolvedNotice(id, Guid.NewGuid(), recipient.Id, Guid.NewGuid(), "DismissedNoFinancialChange"), ct),

            "ReportCreated" => await service.CreateAsync(new ReportCreatedNotice(id, Guid.NewGuid(), recipient.Id, "Spam"), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        };

        result.Should().ContainSingle(m => m.Item.UserId == recipient.Id)
            .Which.Item.DeepLink.Should().Be(expectedDeepLink);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Tutor)]
    public async Task ReportResolved_WarningIssued_SameRoleParticipants_SeparatesPrivateLinkAndCriticalFlag(UserRole sharedRole)
    {
        var reporter = new User { Id = Guid.NewGuid(), Email = "reporter@example.org", FullName = "Reporter", Role = sharedRole, Status = AccountStatus.Active };
        var reported = new User { Id = Guid.NewGuid(), Email = "reported@example.org", FullName = "Reported", Role = sharedRole, Status = AccountStatus.Active };
        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { reporter, reported }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        var service = _email.CreateService(_dbContextMock.Object);
        var reportId = Guid.NewGuid();

        var messages = await service.CreateAsync(
            new ReportResolvedNotice(reportId, reported.Id, reporter.Id, "WarningIssued", "Vi phạm quy tắc cộng đồng"),
            CancellationToken.None);

        messages.Should().HaveCount(2);
        var reporterNotif = notifications.Single(n => n.UserId == reporter.Id);
        reporterNotif.DeepLink.Should().Be($"/app/reports?reportId={reportId}");
        reporterNotif.IsCritical.Should().BeFalse();

        var reportedNotif = notifications.Single(n => n.UserId == reported.Id);
        reportedNotif.DeepLink.Should().BeEmpty();
        reportedNotif.IsCritical.Should().BeTrue();
        reportedNotif.Title.Should().Be("Cảnh báo từ TutorHub");
    }

    [Fact]
    public async Task TutorApplicationSubmitted_NotifiesOnlyActiveAdmins_AndSkipsInactiveOrNonAdminAccounts()
    {
        var activeAdmin1 = new User { Id = Guid.NewGuid(), Email = "admin1@tutorhub.local", Role = UserRole.Admin, Status = AccountStatus.Active };
        var activeAdmin2 = new User { Id = Guid.NewGuid(), Email = "admin2@tutorhub.local", Role = UserRole.Admin, Status = AccountStatus.Active };
        var suspendedAdmin = new User { Id = Guid.NewGuid(), Email = "susp-admin@tutorhub.local", Role = UserRole.Admin, Status = AccountStatus.Suspended };
        var bannedAdmin = new User { Id = Guid.NewGuid(), Email = "ban-admin@tutorhub.local", Role = UserRole.Admin, Status = AccountStatus.Banned };
        var activeTutor = new User { Id = Guid.NewGuid(), Email = "tutor@tutorhub.local", Role = UserRole.Tutor, Status = AccountStatus.Active };
        var activeStudent = new User { Id = Guid.NewGuid(), Email = "student@tutorhub.local", Role = UserRole.Student, Status = AccountStatus.Active };

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(
            new List<User> { activeAdmin1, activeAdmin2, suspendedAdmin, bannedAdmin, activeTutor, activeStudent }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        var service = _email.CreateService(_dbContextMock.Object);

        var messages = await service.CreateAsync(new TutorApplicationSubmittedNotice(Guid.NewGuid(), activeTutor.Id), CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        notifications.Select(n => n.UserId).Should().BeEquivalentTo([activeAdmin1.Id, activeAdmin2.Id]);
        _email.Sent.Select(e => e.ToEmail).Should().BeEquivalentTo([activeAdmin1.Email, activeAdmin2.Email]);
    }

    [Fact]
    public async Task CreateAsync_SkipsIneligibleAccountStatusesAndEmptyRecipientIds()
    {
        var activeStudent = new User { Id = Guid.NewGuid(), Email = "active@example.org", Role = UserRole.Student, Status = AccountStatus.Active };
        var suspendedTutor = new User { Id = Guid.NewGuid(), Email = "suspended@example.org", Role = UserRole.Tutor, Status = AccountStatus.Suspended };
        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { activeStudent, suspendedTutor }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        var service = _email.CreateService(_dbContextMock.Object);

        var messages = await service.CreateAsync(
            new DisputeCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), activeStudent.Id, suspendedTutor.Id), CancellationToken.None);
        var emptyMessages = await service.CreateAsync(
            new ReportCreatedNotice(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "Spam"), CancellationToken.None);

        messages.Should().ContainSingle().Which.Item.UserId.Should().Be(activeStudent.Id);
        emptyMessages.Should().BeEmpty();
    }

    [Fact]
    public async Task ReminderAndGraceNotices_PreserveDistinctDeduplicationKeys()
    {
        var now = StubClock.Instance.UtcNow;
        var student = new User { Id = Guid.NewGuid(), Email = "student@example.org", Role = UserRole.Student, Status = AccountStatus.Active };
        var sessionId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var startAt = now.AddHours(24);
        var scheduled = new Session { Id = sessionId, EnrollmentId = enrollmentId, SessionNumber = 1 };
        scheduled.Schedule(startAt, startAt.AddHours(1), now);

        var graceSessionId = Guid.NewGuid();
        var awaiting = new Session { Id = graceSessionId, EnrollmentId = enrollmentId, SessionNumber = 2 };
        awaiting.Schedule(now.AddHours(-11), now.AddHours(-10), now.AddDays(-1));
        awaiting.TryStartGracePeriod(now.AddHours(-10), TimeSpan.FromHours(12));
        var graceEndsAt = awaiting.GracePeriodEndsAt!.Value;

        var notifications = new List<Notification>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { student }).Object);
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { scheduled, awaiting }).Object);
        _dbContextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        var service = _email.CreateService(_dbContextMock.Object);

        var startReminder = await service.CreateAsync(
            new SessionReminderDueNotice(sessionId, enrollmentId, student.Id, Guid.NewGuid(), startAt), CancellationToken.None);
        var graceStarted = await service.CreateAsync(
            new GracePeriodStartedNotice(graceSessionId, enrollmentId, student.Id, Guid.NewGuid(), graceEndsAt), CancellationToken.None);
        var graceClosing = await service.CreateAsync(
            new GracePeriodClosingSoonNotice(graceSessionId, enrollmentId, student.Id, Guid.NewGuid(), 2, graceEndsAt), CancellationToken.None);

        startReminder.Single().Item.DeduplicationKey.Should().Be($"session:{sessionId}:start:{startAt.Ticks}");
        graceStarted.Single().Item.DeduplicationKey.Should().Be($"session:{graceSessionId}:grace:{graceEndsAt.Ticks}");
        graceClosing.Single().Item.DeduplicationKey.Should().Be($"session:{graceSessionId}:grace:{graceEndsAt.Ticks}");
    }

    [Fact]
    public async Task SingleChannelFailure_DoesNotBlockOtherChannelForSameRecipient_OrNextRecipient()
    {
        var student = new User { Id = Guid.NewGuid(), Email = "student-ch@example.com", Role = UserRole.Student, Status = AccountStatus.Active };
        var tutor = new User { Id = Guid.NewGuid(), Email = "tutor-ch@example.com", Role = UserRole.Tutor, Status = AccountStatus.Active };
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { student, tutor }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);

        // SignalR fails ONLY for student; Email succeeds for both; SignalR succeeds for tutor.
        _notificationServiceMock
            .Setup(r => r.SendRealtimeNotificationAsync(student.Id, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SignalR unavailable"));
        var service = new NotificationService(
            _dbContextMock.Object,
            _email,
            StubClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "https://test.local" }),
            NullLogger<NotificationService>.Instance,
            _notificationServiceMock.Object);

        var start = StubClock.Instance.UtcNow.AddDays(2);
        var messages = await service.CreateAsync(
            new SessionScheduledNotice(Guid.NewGuid(), Guid.NewGuid(), student.Id, tutor.Id, start, start.AddHours(1)),
            CancellationToken.None);

        await service.SendAsync(messages, CancellationToken.None);

        // Same recipient (student) still receives email despite SignalR error; next recipient (tutor) receives both channels.
        _email.Sent.Select(e => e.ToEmail).Should().Equal(student.Email, tutor.Email);
        _notificationServiceMock.Verify(
            r => r.SendRealtimeNotificationAsync(tutor.Id, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
