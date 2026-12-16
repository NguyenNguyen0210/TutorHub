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
using TutorHub.Application.Features.Reviews.CreateEnrollmentReview;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Reviews.CreateEnrollmentReview;

public class CreateEnrollmentReviewCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly CreateEnrollmentReviewCommandHandler _handler;

    private readonly List<Enrollment> _enrollments = new();
    private readonly List<Review> _reviews = new();
    private readonly List<TutorProfile> _tutorProfiles = new();

    public CreateEnrollmentReviewCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(_enrollments).Object);
        _contextMock.Setup(c => c.Reviews).Returns(MockDbSetHelper.CreateMockDbSet(_reviews).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(_tutorProfiles).Object);

        _handler = new CreateEnrollmentReviewCommandHandler(_contextMock.Object, StubClock.Instance, _currentUser);
    }

    [Fact]
    public async Task Handle_WhenEnrollmentNotFound_ShouldThrowNotFoundException()
    {
        // Arrange
        _currentUser.Set(Guid.NewGuid(), UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(Guid.NewGuid(), 5, "Great lesson!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WhenUserNotStudentOfEnrollment_ShouldThrowForbiddenException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 1
        };
        _enrollments.Add(enrollment);

        var differentUserId = Guid.NewGuid();
        _currentUser.Set(differentUserId, UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(enrollment.Id, 5, "Great lesson!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ForbiddenException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("Only the student enrolled"));
    }

    [Fact]
    public async Task Handle_WhenEnrollmentNotCompleted_ShouldThrowConflictException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 2
        }; // Status defaults to Active
        _enrollments.Add(enrollment);

        _currentUser.Set(studentUser.Id, UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(enrollment.Id, 5, "Great lesson!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("completed enrollments"));
    }

    [Fact]
    public async Task Handle_WhenReviewWindowHasExpired_ShouldThrowConflictException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 1
        };

        // Active lifecycle required before recording completion.
        enrollment.Activate();

        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1 };
        session.Schedule(DateTime.UtcNow.AddDays(-40), DateTime.UtcNow.AddDays(-40).AddHours(1));
        session.Complete();
        enrollment.Sessions.Add(session);
        enrollment.RecordCompletedSession(session.Id); // Sets CompletedAt = UtcNow

        // Simulate that the enrollment completed 35 days ago (Review window > 30 days)
        typeof(Enrollment).GetProperty(nameof(Enrollment.CompletedAt))!
            .SetValue(enrollment, DateTime.UtcNow.AddDays(-35));

        _enrollments.Add(enrollment);

        _currentUser.Set(studentUser.Id, UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(enrollment.Id, 5, "Late review attempt");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("review window for this completed enrollment has expired"));
    }

    [Fact]
    public async Task Handle_WhenReviewAlreadyExistsForEnrollment_ShouldThrowConflictException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 1
        };

        // Active lifecycle required before recording completion.
        enrollment.Activate();

        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1 };
        session.Schedule(DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1));
        session.Complete();
        enrollment.Sessions.Add(session);
        enrollment.RecordCompletedSession(session.Id); // Transitions to Completed
        _enrollments.Add(enrollment);

        var existingReview = Review.Create(enrollment.Id, 5, "Existing review");
        existingReview.Id = Guid.NewGuid();
        _reviews.Add(existingReview);

        _currentUser.Set(studentUser.Id, UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(enrollment.Id, 4, "Second review attempt");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("already been submitted"));
    }

    [Fact]
    public async Task Handle_WhenValidReview_ShouldCreateReviewAndInvalidateCaches()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).WithFullName("Alice Smith").Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            User = tutorUser
        };
        // stats owned by domain � seed via ApplyReview (prior 4.0 x1).
        _tutorProfiles.Add(tutorProfile);

        // An existing previous review for another completed enrollment of the same tutor
        var prevEnrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            StudentProfileId = Guid.NewGuid()
        };
        _enrollments.Add(prevEnrollment);

        var prevReview = Review.Create(prevEnrollment.Id, 4, null);
        prevReview.Id = Guid.NewGuid();
        prevReview.Enrollment = prevEnrollment;
        _reviews.Add(prevReview);

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 1
        };

        // Active lifecycle required before recording completion.
        enrollment.Activate();

        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1 };
        session.Schedule(DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1));
        session.Complete();
        enrollment.Sessions.Add(session);
        enrollment.RecordCompletedSession(session.Id);
        _enrollments.Add(enrollment);

        var serviceCacheMock = new Mock<IServiceDetailCacheService>();
        var tutorCacheMock = new Mock<ITutorProfileCacheService>();
        var handler = new CreateEnrollmentReviewCommandHandler(
            _contextMock.Object,
            StubClock.Instance,
            _currentUser,
            serviceCache: serviceCacheMock.Object,
            tutorCache: tutorCacheMock.Object);

        _currentUser.Set(studentUser.Id, UserRole.Student);
        var command = new CreateEnrollmentReviewCommand(enrollment.Id, 5, "Outstanding teaching!");

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.EnrollmentId.Should().Be(enrollment.Id);
        result.Rating.Should().Be(5);
        result.Comment.Should().Be("Outstanding teaching!");
        result.StudentName.Should().Be("Alice Smith");
        result.IsRemoved.Should().BeFalse();

        _reviews.Should().HaveCount(2);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        serviceCacheMock.Verify(c => c.InvalidateServiceDetailAsync(enrollment.ServiceId, It.IsAny<CancellationToken>()), Times.Once);
        tutorCacheMock.Verify(c => c.InvalidateTutorProfileAsync(tutorProfile.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenUniqueIndexViolationOccurs_ShouldThrowConflictException()
    {
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };
        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            TotalSessions = 1
        };
        enrollment.Activate();
        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1 };
        session.Schedule(DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1));
        session.Complete();
        enrollment.Sessions.Add(session);
        enrollment.RecordCompletedSession(session.Id);
        _enrollments.Add(enrollment);

        _contextMock
            .Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException(
                "duplicate",
                new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: "IX_Reviews_EnrollmentId")));

        _currentUser.Set(studentUser.Id, UserRole.Student);
        var act = () => _handler.Handle(new CreateEnrollmentReviewCommand(enrollment.Id, 5, "Great"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>()
            .WithMessage("*already been submitted*");
    }
}
