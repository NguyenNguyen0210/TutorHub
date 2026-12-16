using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Events;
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
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Notifications.EventHandlers;
using TutorHub.Application.Options;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Reminders;

public class ReminderEventNotificationTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<ILogger<SessionNotificationHandler>> _loggerMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();

    private SessionNotificationHandler CreateHandler()
    {
        var writer = new NotificationWriter(
            _dbContextMock.Object,
            StubClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "https://test.tutorhub.local" }),
            NullLogger<NotificationWriter>.Instance,
            _notificationServiceMock.Object);

        return new SessionNotificationHandler(writer, _dbContextMock.Object, StubClock.Instance, _loggerMock.Object);
    }

    [Fact]
    public async Task Handle_SessionReminderDueEvent_CreatesNotificationsAndEmailsForBothParticipants()
    {
        // Arrange
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "student@test.com",
            FullName = "Student Test",
            Role = UserRole.Student
        };
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "tutor@test.com",
            FullName = "Tutor Test",
            Role = UserRole.Tutor
        };

        var sessionId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var startAt = StubClock.Instance.UtcNow.AddHours(24);
        var session = new Session { Id = sessionId, EnrollmentId = enrollmentId, SessionNumber = 1 };
        session.Schedule(startAt, startAt.AddHours(1), StubClock.Instance.UtcNow);

        var users = new List<User> { studentUser, tutorUser };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = CreateHandler();

        var domainEvent = new SessionReminderDueEvent(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id,
            StartAt: startAt
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert

        notifications.Should().HaveCount(2);
        notifications.Select(n => n.UserId).Should().Contain(new[] { studentUser.Id, tutorUser.Id });
        notifications.All(n => n.Type == BusinessEventTypes.SessionReminderDue).Should().BeTrue();

        emailDeliveries.Should().HaveCount(2);
        emailDeliveries.Select(e => e.ToEmail).Should().Contain(new[] { "student@test.com", "tutor@test.com" });
        emailDeliveries.All(e => e.Status == EmailDeliveryStatus.Pending).Should().BeTrue();
    }

    [Fact]
    public async Task Handle_GracePeriodClosingSoonEvent_CreatesNotificationAndEmailForStudent()
    {
        // Arrange
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "student@test.com",
            FullName = "Student Test",
            Role = UserRole.Student
        };
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "tutor@test.com",
            FullName = "Tutor Test",
            Role = UserRole.Tutor
        };

        var users = new List<User> { studentUser, tutorUser };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        var now = StubClock.Instance.UtcNow;
        var sessionId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var session = new Session { Id = sessionId, EnrollmentId = enrollmentId, SessionNumber = 2 };
        session.Schedule(now.AddHours(-11), now.AddHours(-10), now.AddDays(-1));
        session.TryStartGracePeriod(now.AddHours(-10), TimeSpan.FromHours(12));

        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = CreateHandler();

        var domainEvent = new GracePeriodClosingSoonEvent(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id,
            SessionNumber: 2,
            GracePeriodEndsAt: session.GracePeriodEndsAt!.Value
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert

        notifications.Should().HaveCount(1);
        notifications[0].UserId.Should().Be(studentUser.Id);
        notifications[0].Type.Should().Be(BusinessEventTypes.GracePeriodClosingSoon);

        emailDeliveries.Should().HaveCount(1);
        emailDeliveries[0].ToEmail.Should().Be("student@test.com");
    }

    [Fact]
    public async Task Handle_WhenAlreadyProcessed_SkipsExecution()
    {
        // Arrange
        var existingEventId = Guid.NewGuid();
        var users = new List<User>();
        var notifications = new List<Notification>
        {
            new() { Id = Guid.NewGuid(), EventId = existingEventId, UserId = Guid.NewGuid(), Title = "Old", Message = "Old", Type = "Test", DeduplicationKey = $"event:{existingEventId}" }
        };
        var emailDeliveries = new List<EmailDelivery>();

        var sessionId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var startAt = StubClock.Instance.UtcNow.AddHours(24);
        var session = new Session { Id = sessionId, EnrollmentId = enrollmentId, SessionNumber = 1 };
        session.Schedule(startAt, startAt.AddHours(1), StubClock.Instance.UtcNow);

        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);

        var handler = CreateHandler();

        var domainEvent = new SessionReminderDueEvent(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: Guid.NewGuid(),
            TutorUserId: Guid.NewGuid(),
            StartAt: startAt,
            EventId: existingEventId
        );

        // Act
        await handler.Handle(domainEvent, CancellationToken.None);

        // Assert
        notifications.Should().HaveCount(1);
        emailDeliveries.Should().BeEmpty();
    }
}
