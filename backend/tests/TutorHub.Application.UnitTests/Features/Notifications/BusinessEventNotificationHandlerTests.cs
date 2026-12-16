using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Options;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Application.Features.Notifications.EventHandlers;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Notifications;

public class BusinessEventNotificationHandlerTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();

    private NotificationWriter CreateWriter() => new(
        _dbContextMock.Object,
        StubClock.Instance,
        Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "https://test.tutorhub.local" }),
        NullLogger<NotificationWriter>.Instance,
        _notificationServiceMock.Object);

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
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new MarketplaceNotificationHandler(CreateWriter(), _dbContextMock.Object);

        var domainEvent = new TutorApplicationSubmittedEvent(
            ApplicationId: Guid.NewGuid(),
            TutorUserId: Guid.NewGuid()
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert
        notifications.Should().HaveCount(1);
        notifications[0].UserId.Should().Be(adminUser.Id);
        notifications[0].Type.Should().Be(BusinessEventTypes.TutorApplicationSubmitted);
        notifications[0].DeduplicationKey.Should().Be($"event:{domainEvent.EventId}");

        emailDeliveries.Should().HaveCount(1);
        emailDeliveries[0].ToEmail.Should().Be("admin@tutorhub.com");
        emailDeliveries[0].Status.Should().Be(EmailDeliveryStatus.Pending);
        emailDeliveries[0].Subject.Should().Contain("hồ sơ gia sư");
        emailDeliveries[0].Body.Should().Contain("<html lang=\"vi\">");
        emailDeliveries[0].Body.Should().Contain($"https://test.tutorhub.local/app/notifications/{notifications[0].Id}");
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
            new() { Id = Guid.NewGuid(), EventId = existingEventId, UserId = adminUser.Id, Title = "Old", Message = "Old", Type = BusinessEventTypes.TutorApplicationSubmitted, DeduplicationKey = $"event:{existingEventId}" }
        };
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new MarketplaceNotificationHandler(CreateWriter(), _dbContextMock.Object);

        var domainEvent = new TutorApplicationSubmittedEvent(
            ApplicationId: Guid.NewGuid(),
            TutorUserId: Guid.NewGuid(),
            EventId: existingEventId
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert (Note: Deduplication prevents double notification)
        notifications.Should().HaveCount(1);
        emailDeliveries.Should().BeEmpty();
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
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new EnrollmentNotificationHandler(CreateWriter());

        var enrollmentId = Guid.NewGuid();
        var paymentEvent = new PaymentSucceededEvent(
            BookingId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(900_000m),
            EnrollmentId: enrollmentId);

        var activationEvent = new EnrollmentActivatedEvent(
            EnrollmentId: enrollmentId,
            StudentId: Guid.NewGuid(),
            TutorId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id
        );

        // Act
        await handler.Handle(paymentEvent, CancellationToken.None);
        await handler.Handle(activationEvent, CancellationToken.None);

        // Assert: Student receives exactly 1 consolidated notification + 1 email (from PaymentSucceededEvent),
        // and Tutor receives exactly 1 activation notification + 1 email (from EnrollmentActivatedEvent).
        notifications.Where(n => n.UserId == studentUser.Id).Should().ContainSingle()
            .Which.Type.Should().Be(BusinessEventTypes.PaymentSucceeded);
        notifications.Where(n => n.UserId == tutorUser.Id).Should().ContainSingle()
            .Which.Type.Should().Be(BusinessEventTypes.EnrollmentActivated);

        emailDeliveries.Where(e => e.ToEmail == "student@example.com").Should().ContainSingle();
        emailDeliveries.Where(e => e.ToEmail == "tutor@example.com").Should().ContainSingle();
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
        var emailDeliveries = new List<EmailDelivery>();
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new SessionNotificationHandler(CreateWriter(), _dbContextMock.Object, StubClock.Instance, NullLogger<SessionNotificationHandler>.Instance);

        var reminderStart = reason == "already-started" ? now.AddMinutes(-5) : originalStart;
        await handler.Handle(new SessionReminderDueEvent(
            session.Id, session.EnrollmentId, Guid.NewGuid(), Guid.NewGuid(), reminderStart), CancellationToken.None);

        notifications.Should().BeEmpty();
        emailDeliveries.Should().BeEmpty();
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
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new DisputeNotificationHandler(CreateWriter());

        var domainEvent = new ReportResolvedEvent(
            ReportId: reportId,
            ReportedUserId: reportedUserId,
            ReporterUserId: reporterUserId,
            Decision: "WarningIssued",
            Resolution: "Violation of code of conduct"
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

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
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(new List<EmailDelivery>()).Object);
        var handler = new DisputeNotificationHandler(CreateWriter());
        var domainEvent = new ReportResolvedEvent(Guid.NewGuid(), Guid.Empty, reporter.Id, decision, "Resolution text");
        await handler.Handle(domainEvent, CancellationToken.None);
        notifications.Should().ContainSingle().Which.DeepLink.Should().Be($"/app/reports?reportId={domainEvent.ReportId}");
        notifications.Single().UserId.Should().Be(reporter.Id);
    }

    [Fact]
    public async Task Handle_WhenDbUpdateExceptionIsDuplicate_GracefullyIgnored()
    {
        // Arrange
        var user = new User { Id = Guid.NewGuid(), Email = "user@example.com", FullName = "User" };
        var users = new List<User> { user };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var domainEvent = new ReportResolvedEvent(
            ReportId: Guid.NewGuid(),
            ReportedUserId: user.Id,
            ReporterUserId: Guid.NewGuid(),
            Decision: "WarningIssued",
            Resolution: "Warning text"
        );

        var duplicateException = new DbUpdateException(
            "An error occurred while saving the entity changes.",
            new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: DbUpdateExceptionExtensions.NotificationsDedupIndex));

        _dbContextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => notifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Type = domainEvent.EventType,
                DeduplicationKey = NotificationIdentity.ForEvent(domainEvent),
                Title = "Existing",
                Message = "Existing"
            }))
            .ThrowsAsync(duplicateException);

        var handler = new DisputeNotificationHandler(CreateWriter());

        // Act - should not throw
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert: swallowed gracefully due to duplicate delivery
        _notificationServiceMock.Verify(n => n.SendRealtimeNotificationAsync(It.IsAny<Guid>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenDbUpdateExceptionIsPartialDuplicate_RethrowsForOutboxRetry()
    {
        var reporter = new User { Id = Guid.NewGuid(), Email = "reporter@example.com", FullName = "Reporter" };
        var reported = new User { Id = Guid.NewGuid(), Email = "reported@example.com", FullName = "Reported" };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { reporter, reported }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var domainEvent = new ReportResolvedEvent(
            ReportId: Guid.NewGuid(),
            ReportedUserId: reported.Id,
            ReporterUserId: reporter.Id,
            Decision: "WarningIssued",
            Resolution: "Warning text"
        );

        var duplicateException = new DbUpdateException(
            "An error occurred while saving the entity changes.",
            new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: DbUpdateExceptionExtensions.NotificationsDedupIndex));

        // Only reporter's notification exists; reported's is missing -> must rethrow so Outbox retries in a fresh scope
        _dbContextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                notifications.Clear();
                notifications.Add(new Notification
                {
                    Id = Guid.NewGuid(),
                    UserId = reporter.Id,
                    Type = domainEvent.EventType,
                    DeduplicationKey = NotificationIdentity.ForEvent(domainEvent),
                    Title = "Existing",
                    Message = "Existing"
                });
            })
            .ThrowsAsync(duplicateException);

        var handler = new DisputeNotificationHandler(CreateWriter());
        var act = () => handler.Handle(domainEvent, CancellationToken.None);
        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Handle_WhenDbUpdateExceptionIsOtherDatabaseError_RethrowsException()
    {
        // Arrange
        var user = new User { Id = Guid.NewGuid(), Email = "user@example.com", FullName = "User" };
        var users = new List<User> { user };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var otherDbException = new DbUpdateException(
            "An error occurred while saving the entity changes.",
            new Exception("22001: value too long for type character varying(500)"));

        _dbContextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(otherDbException);

        var handler = new DisputeNotificationHandler(CreateWriter());

        var domainEvent = new ReportResolvedEvent(
            ReportId: Guid.NewGuid(),
            ReportedUserId: user.Id,
            ReporterUserId: Guid.NewGuid(),
            Decision: "WarningIssued",
            Resolution: "Warning text"
        );

        // Act & Assert: must rethrow to let outbox retry mechanism handle it
        var act = () => handler.Handle(domainEvent, CancellationToken.None);
        await act.Should().ThrowAsync<DbUpdateException>();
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
        var emailDeliveries = new List<EmailDelivery>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { studentUser }).Object);
        _dbContextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new WalletNotificationHandler(CreateWriter(), _dbContextMock.Object, NullLogger<WalletNotificationHandler>.Instance);

        var enrollmentId = Guid.NewGuid();
        await handler.Handle(new RefundCreatedEvent(
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(300_000m),
            TransactionId: refundTx.Id), CancellationToken.None);
        await handler.Handle(new RefundCompletedEvent(
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(300_000m),
            TransactionId: refundTx.Id), CancellationToken.None);

        notifications.Should().ContainSingle()
            .Which.Type.Should().Be(BusinessEventTypes.RefundCompleted);
        emailDeliveries.Should().ContainSingle();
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
        var emailDeliveries = new List<EmailDelivery>();
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { studentUser }).Object);
        _dbContextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new WalletNotificationHandler(CreateWriter(), _dbContextMock.Object, NullLogger<WalletNotificationHandler>.Instance);

        await handler.Handle(new RefundCreatedEvent(
            EnrollmentId: Guid.NewGuid(),
            StudentUserId: studentUser.Id,
            Amount: new MoneyDto(300_000m),
            TransactionId: refundTx.Id), CancellationToken.None);

        notifications.Should().ContainSingle()
            .Which.Type.Should().Be(BusinessEventTypes.RefundCreated);
        emailDeliveries.Should().ContainSingle();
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
        var emailDeliveries = new List<EmailDelivery>();
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new SessionNotificationHandler(CreateWriter(), _dbContextMock.Object, StubClock.Instance, NullLogger<SessionNotificationHandler>.Instance);

        await handler.Handle(new GracePeriodClosingSoonEvent(
            session.Id, session.EnrollmentId, Guid.NewGuid(), Guid.NewGuid(), 1, session.GracePeriodEndsAt ?? now.AddHours(2)),
            CancellationToken.None);

        notifications.Should().BeEmpty();
        emailDeliveries.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_SessionCompletedEvent_UsesPassiveAcceptanceCopy_NotMutualConfirmation()
    {
        var student = new User { Id = Guid.NewGuid(), Email = "student-complete@example.com", FullName = "Student", Role = UserRole.Student };
        var tutor = new User { Id = Guid.NewGuid(), Email = "tutor-complete@example.com", FullName = "Tutor", Role = UserRole.Tutor };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { student, tutor }).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = new SessionNotificationHandler(CreateWriter(), _dbContextMock.Object, StubClock.Instance, NullLogger<SessionNotificationHandler>.Instance);

        await handler.Handle(new SessionCompletedEvent(
            Guid.NewGuid(), Guid.NewGuid(), student.Id, tutor.Id, new MoneyDto(300_000m)), CancellationToken.None);

        notifications.Should().HaveCount(2);
        notifications.Should().OnlyContain(n =>
            n.Message.Contains("12 giờ", StringComparison.OrdinalIgnoreCase) &&
            !n.Message.Contains("xác nhận từ hai bên", StringComparison.OrdinalIgnoreCase) &&
            !n.Message.Contains("confirmed by both parties", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(BusinessEventTypes.StudentTopUpConfirmed, true, true)]
    [InlineData(BusinessEventTypes.StudentTopUpRejected, true, true)]
    [InlineData(BusinessEventTypes.StudentWithdrawalCompleted, true, true)]
    [InlineData(BusinessEventTypes.StudentWithdrawalFailed, true, true)]
    [InlineData(BusinessEventTypes.ReportResolved, true, false)]
    [InlineData(BusinessEventTypes.StudentWalletPaymentSucceeded, false, false)]
    public void NotificationDeliveryPolicy_MatchesLesson82Matrix(
        string eventType,
        bool expectedEmail,
        bool expectedCritical)
    {
        NotificationDeliveryPolicy.ShouldSendEmail(eventType).Should().Be(expectedEmail);
        NotificationDeliveryPolicy.IsCriticalNotification(eventType).Should().Be(expectedCritical);
    }
}
