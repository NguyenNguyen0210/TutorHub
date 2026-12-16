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
using TutorHub.Application.Features.Reviews.AdminModerateReview;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Reviews.AdminModerateReview;

public class AdminModerateReviewCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly Mock<IAuditLogService> _auditLogServiceMock = new();
    private readonly AdminModerateReviewCommandHandler _handler;

    private readonly List<Review> _reviews = new();
    private readonly List<TutorProfile> _tutorProfiles = new();
    private readonly List<Enrollment> _enrollments = new();

    public AdminModerateReviewCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Reviews).Returns(MockDbSetHelper.CreateMockDbSet(_reviews).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(_tutorProfiles).Object);
        _contextMock.Setup(c => c.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(_enrollments).Object);

        _handler = new AdminModerateReviewCommandHandler(_contextMock.Object, _currentUser, _auditLogServiceMock.Object);
    }

    [Fact]
    public async Task Handle_WhenReviewNotFound_ShouldThrowNotFoundException()
    {
        // Arrange
        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        var command = new AdminModerateReviewCommand(Guid.NewGuid(), "Violates policy");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WhenReviewAlreadyRemoved_ShouldThrowConflictException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfile = studentProfile,
            TutorProfile = tutorProfile,
            TutorProfileId = tutorProfile.Id
        };
        _enrollments.Add(enrollment);

        // content set via factory; moderation via domain method.
        var review = Review.Create(enrollment.Id, 1, null);
        review.Id = Guid.NewGuid();
        review.Enrollment = enrollment;
        review.RemoveByAdmin("Already removed reason", Guid.NewGuid());
        _reviews.Add(review);

        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        var command = new AdminModerateReviewCommand(review.Id, "Second removal attempt");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("already been removed"));
        _auditLogServiceMock.Verify(a => a.LogAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<Guid?>(),
            It.IsAny<object?>(),
            It.IsAny<object?>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenValidAdmin_ShouldMarkRemovedWriteAuditAndInvalidateCaches()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).WithFullName("Bob Green").Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            User = tutorUser
        };
        _tutorProfiles.Add(tutorProfile);

        // Review 1: Rating 5 (Valid, will remain)
        var enrollment1 = new Enrollment
        {
            Id = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            StudentProfile = studentProfile,
            TutorProfile = tutorProfile,
            TutorProfileId = tutorProfile.Id
        };
        _enrollments.Add(enrollment1);
        var review1 = Review.Create(enrollment1.Id, 5, null);
        review1.Id = Guid.NewGuid();
        review1.Enrollment = enrollment1;
        _reviews.Add(review1);

        // Review 2: Rating 1 (To be removed by moderation)
        var enrollment2 = new Enrollment
        {
            Id = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            StudentProfile = studentProfile,
            TutorProfile = tutorProfile,
            TutorProfileId = tutorProfile.Id
        };
        _enrollments.Add(enrollment2);
        var review2 = Review.Create(enrollment2.Id, 1, null);
        review2.Id = Guid.NewGuid();
        review2.Enrollment = enrollment2;
        _reviews.Add(review2);

        var serviceCacheMock = new Mock<IServiceDetailCacheService>();
        var tutorCacheMock = new Mock<ITutorProfileCacheService>();
        var handler = new AdminModerateReviewCommandHandler(
            _contextMock.Object,
            _currentUser,
            _auditLogServiceMock.Object,
            serviceCacheMock.Object,
            tutorCacheMock.Object);

        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var command = new AdminModerateReviewCommand(review2.Id, "Profanity in review text");

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.IsRemoved.Should().BeTrue();
        review2.IsRemoved.Should().BeTrue();
        review2.RemovalReason.Should().Be("Profanity in review text");
        review2.RemovedByAdminId.Should().Be(adminId);
        review1.IsRemoved.Should().BeFalse();

        _auditLogServiceMock.Verify(a => a.LogAsync(
            "REVIEW_MODERATED",
            "Review",
            review2.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            null,
            null,
            null,
            It.IsAny<CancellationToken>()), Times.Once);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        serviceCacheMock.Verify(c => c.InvalidateServiceDetailAsync(enrollment2.ServiceId, It.IsAny<CancellationToken>()), Times.Once);
        tutorCacheMock.Verify(c => c.InvalidateTutorProfileAsync(tutorProfile.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenConcurrentRemovalTriggersDbUpdateConcurrencyException_ShouldThrowConflictAndSkipCacheInvalidation()
    {
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };
        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };
        var enrollment = new Enrollment { Id = Guid.NewGuid(), ServiceId = Guid.NewGuid(), StudentProfile = studentProfile, TutorProfile = tutorProfile, TutorProfileId = tutorProfile.Id };
        var review = Review.Create(enrollment.Id, 2, "Needs moderation");
        review.Id = Guid.NewGuid();
        review.Enrollment = enrollment;
        _reviews.Add(review);

        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException());

        var serviceCacheMock = new Mock<IServiceDetailCacheService>();
        var tutorCacheMock = new Mock<ITutorProfileCacheService>();
        var handler = new AdminModerateReviewCommandHandler(_contextMock.Object, _currentUser, _auditLogServiceMock.Object, serviceCacheMock.Object, tutorCacheMock.Object);

        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);

        var act = () => handler.Handle(new AdminModerateReviewCommand(review.Id, "Concurrent moderation"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
        serviceCacheMock.Verify(c => c.InvalidateServiceDetailAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        tutorCacheMock.Verify(c => c.InvalidateTutorProfileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
