using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Reminders;

public class SessionReminderNotificationTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly RecordingEmailSender _email = new();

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

        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new SessionReminderDueNotice(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id,
            StartAt: startAt
        );

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert

        notifications.Should().HaveCount(2);
        notifications.Select(n => n.UserId).Should().Contain(new[] { studentUser.Id, tutorUser.Id });
        notifications.All(n => n.Type == NotificationTypes.SessionReminderDue).Should().BeTrue();

        _email.Sent.Should().HaveCount(2);
        _email.Sent.Select(e => e.ToEmail).Should().Contain(new[] { "student@test.com", "tutor@test.com" });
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

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new GracePeriodClosingSoonNotice(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: studentUser.Id,
            TutorUserId: tutorUser.Id,
            SessionNumber: 2,
            GracePeriodEndsAt: session.GracePeriodEndsAt!.Value
        );

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert

        notifications.Should().HaveCount(1);
        notifications[0].UserId.Should().Be(studentUser.Id);
        notifications[0].Type.Should().Be(NotificationTypes.GracePeriodClosingSoon);

        _email.Sent.Should().HaveCount(1);
        _email.Sent.First().ToEmail.Should().Be("student@test.com");
    }

    [Fact]
    public async Task Handle_WhenAlreadyProcessed_SkipsExecution()
    {
        // Arrange
        var student = new User { Id = Guid.NewGuid(), Email = "student@example.com", Role = UserRole.Student };
        var users = new List<User> { student };
        var sessionId = Guid.NewGuid();
        var enrollmentId = Guid.NewGuid();
        var startAt = StubClock.Instance.UtcNow.AddHours(24);
        var notifications = new List<Notification>
        {
            new()
            {
                Id = Guid.NewGuid(), EventId = Guid.NewGuid(), UserId = student.Id,
                Title = "Old", Message = "Old", Type = NotificationTypes.SessionReminderDue,
                DeduplicationKey = $"session:{sessionId}:start:{startAt.Ticks}"
            }
        };

        var session = new Session { Id = sessionId, EnrollmentId = enrollmentId, SessionNumber = 1 };
        session.Schedule(startAt, startAt.AddHours(1), StubClock.Instance.UtcNow);

        _dbContextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { session }).Object);
        _dbContextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _dbContextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);

        var service = _email.CreateService(_dbContextMock.Object);

        var domainEvent = new SessionReminderDueNotice(
            SessionId: sessionId,
            EnrollmentId: enrollmentId,
            StudentUserId: student.Id,
            TutorUserId: Guid.NewGuid(),
            StartAt: startAt
        );

        // Act
        var messages = await service.CreateAsync(domainEvent, CancellationToken.None);
        await service.SendAsync(messages, CancellationToken.None);

        // Assert
        notifications.Should().HaveCount(1);
        _email.Sent.Should().BeEmpty();
    }
}
