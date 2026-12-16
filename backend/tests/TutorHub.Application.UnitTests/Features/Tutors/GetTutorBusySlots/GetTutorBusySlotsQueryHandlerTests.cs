using FluentAssertions;
using Moq;
using TutorHub.Application.Common.Exceptions;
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
using TutorHub.Application.Features.Tutors.GetTutorBusySlots;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Tutors.GetTutorBusySlots;

public class GetTutorBusySlotsQueryHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubClock _clock = new(new DateTime(2026, 10, 21, 10, 0, 0, DateTimeKind.Utc));
    private readonly GetTutorBusySlotsQueryHandler _handler;

    public GetTutorBusySlotsQueryHandlerTests()
    {
        _handler = new GetTutorBusySlotsQueryHandler(_contextMock.Object, _clock);
    }

    [Fact]
    public async Task Handle_TutorNotFound_ShouldThrowNotFoundException()
    {
        // Arrange
        _contextMock.Setup(c => c.TutorProfiles)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile>()).Object);

        var query = new GetTutorBusySlotsQuery(Guid.NewGuid());

        // Act & Assert
        await Assert.ThrowsAsync<NotFoundException>(() => _handler.Handle(query, CancellationToken.None));
    }

    [Theory]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.Banned)]
    public async Task Handle_SuspendedOrBannedTutor_ShouldThrowNotFoundException(AccountStatus status)
    {
        var user = new UserBuilder().WithRole(UserRole.Tutor).WithStatus(status).Build();
        var tutor = new TutorProfile { Id = Guid.NewGuid(), UserId = user.Id, User = user };
        var app = new TutorApplication { Id = Guid.NewGuid(), UserId = user.Id, SubmittedAt = _clock.UtcNow };
        app.Approve(Guid.NewGuid());

        _contextMock.Setup(c => c.TutorProfiles)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        _contextMock.Setup(c => c.TutorApplications)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { app }).Object);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _handler.Handle(new GetTutorBusySlotsQuery(tutor.Id), CancellationToken.None));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public async Task Handle_NonUtcFromOrTo_ShouldThrowBadRequestException(DateTimeKind kind)
    {
        var nonUtc = new DateTime(2026, 10, 22, 10, 0, 0, kind);

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _handler.Handle(new GetTutorBusySlotsQuery(Guid.NewGuid(), From: nonUtc), CancellationToken.None));

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _handler.Handle(new GetTutorBusySlotsQuery(Guid.NewGuid(), To: nonUtc), CancellationToken.None));
    }

    [Fact]
    public async Task Handle_TutorNotApproved_ShouldThrowNotFoundException()
    {
        // Arrange
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutor = new TutorProfile { Id = Guid.NewGuid(), UserId = user.Id, User = user };

        _contextMock.Setup(c => c.TutorProfiles)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);

        // Application is Pending, not Approved
        var app = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            SubmittedAt = _clock.UtcNow
        };
        _contextMock.Setup(c => c.TutorApplications)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { app }).Object);

        var query = new GetTutorBusySlotsQuery(tutor.Id);

        // Act & Assert
        await Assert.ThrowsAsync<NotFoundException>(() => _handler.Handle(query, CancellationToken.None));
    }

    [Fact]
    public async Task Handle_ApprovedTutor_ShouldReturnOnlyScheduledSessionsWithinRange()
    {
        // Arrange
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var student = new StudentProfileBuilder().Build();
        var tutor = new TutorProfile { Id = Guid.NewGuid(), UserId = user.Id, User = user };

        var app = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            SubmittedAt = _clock.UtcNow
        };
        app.Approve(Guid.NewGuid());

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            StudentProfileId = student.Id,
            SessionDurationMinutes = 60
        };

        var scheduledSessionInRange = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = enrollment,
            SessionNumber = 1
        };
        scheduledSessionInRange.Schedule(_clock.UtcNow.AddDays(1), _clock.UtcNow.AddDays(1).AddMinutes(60));

        var cancelledSessionInRange = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = enrollment,
            SessionNumber = 2
        };
        cancelledSessionInRange.Schedule(_clock.UtcNow.AddDays(2), _clock.UtcNow.AddDays(2).AddMinutes(60));
        cancelledSessionInRange.Cancel("Cancelled", _clock.UtcNow);

        var outOfRangeSession = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = enrollment,
            SessionNumber = 3
        };
        outOfRangeSession.Schedule(_clock.UtcNow.AddDays(40), _clock.UtcNow.AddDays(40).AddMinutes(60));

        _contextMock.Setup(c => c.TutorProfiles)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        _contextMock.Setup(c => c.TutorApplications)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { app }).Object);
        _contextMock.Setup(c => c.Sessions)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<Session>
            {
                scheduledSessionInRange,
                cancelledSessionInRange,
                outOfRangeSession
            }).Object);

        var query = new GetTutorBusySlotsQuery(tutor.Id);

        // Act
        var result = await _handler.Handle(query, CancellationToken.None);

        // Assert
        result.Should().HaveCount(1);
        result[0].StartAt.Should().Be(scheduledSessionInRange.StartAt!.Value);
        result[0].EndAt.Should().Be(scheduledSessionInRange.EndAt!.Value);
    }
}
