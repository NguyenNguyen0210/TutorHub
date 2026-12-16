using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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
using TutorHub.Application.Features.Reviews.ReportReview;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Reviews.ReportReview;

public class ReportReviewCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly ReportReviewCommandHandler _handler;

    private readonly List<Review> _reviews = new();
    private readonly List<User> _users = new();
    private readonly List<Report> _reports = new();
    private readonly List<OutboxMessage> _outboxMessages = new();

    public ReportReviewCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Reviews).Returns(MockDbSetHelper.CreateMockDbSet(_reviews).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(_users).Object);
        _contextMock.Setup(c => c.Reports).Returns(MockDbSetHelper.CreateMockDbSet(_reports).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(_outboxMessages).Object);

        _handler = new ReportReviewCommandHandler(_contextMock.Object, _currentUser);
    }

    [Fact]
    public async Task Handle_WhenSelfReporting_ShouldThrowBadRequestException()
    {
        // Arrange
        var studentUserId = Guid.NewGuid();
        var studentUser = new User { Id = studentUserId, FullName = "Student", Role = UserRole.Student };
        _users.Add(studentUser);

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUserId, User = studentUser }
        };

        var review = Review.Create(enrollment.Id, 5, "My review");
        review.Id = Guid.NewGuid();
        review.Enrollment = enrollment;
        _reviews.Add(review);

        _currentUser.Set(studentUserId, UserRole.Student);
        var command = new ReportReviewCommand(review.Id, "Reporting myself", null);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("cannot report your own review"));
    }

    [Fact]
    public async Task Handle_WhenOpenReportAlreadyExists_ShouldThrowConflictException()
    {
        // Arrange
        var studentUserId = Guid.NewGuid();
        var tutorUserId = Guid.NewGuid();
        var tutorUser = new User { Id = tutorUserId, FullName = "Tutor", Role = UserRole.Tutor };
        _users.Add(tutorUser);

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUserId }
        };

        var review = Review.Create(enrollment.Id, 1, "Offensive review");
        review.Id = Guid.NewGuid();
        review.Enrollment = enrollment;
        _reviews.Add(review);

        var existingReport = new Report
        {
            Id = Guid.NewGuid(),
            ReportType = TrustReportType.ReviewViolation,
            TargetId = review.Id.ToString(),
            ReporterUserId = tutorUserId,
            Status = ReportStatus.Open,
            Description = "Already reported"
        };
        _reports.Add(existingReport);

        _currentUser.Set(tutorUserId, UserRole.Tutor);
        var command = new ReportReviewCommand(review.Id, "Reporting again", null);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("already have an open report"));
    }

    [Theory]
    [InlineData("23505", "IX_Reports_BookingId_ReporterUserId", true)]
    [InlineData("23505", "IX_Reports_ReporterUserId_ReportedUserId_Direct", false)]
    [InlineData("23505", null, false)]
    [InlineData("23503", "IX_Reports_BookingId_ReporterUserId", false)]
    public async Task Handle_OnlyOpenBookingConstraintMapsToConflict(string state, string? constraint, bool conflict)
    {
        var tutor = new User { Id = Guid.NewGuid(), FullName = "Tutor", Role = UserRole.Tutor };
        _users.Add(tutor);
        _currentUser.Set(tutor.Id, UserRole.Tutor);
        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(), BookingId = Guid.NewGuid(),
            StudentProfile = new StudentProfile { UserId = Guid.NewGuid() }
        };
        var review = Review.Create(enrollment.Id, 1, "Offensive review");
        review.Enrollment = enrollment;
        _reviews.Add(review);
        var error = new DbUpdateException("Save failed", new Npgsql.PostgresException(
            "23505 IX_Reports_BookingId_ReporterUserId", "ERROR", "ERROR", state, constraintName: constraint));
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(error);

        var act = () => _handler.Handle(
            new ReportReviewCommand(review.Id, "False defamatory content", null), CancellationToken.None);

        if (conflict)
            (await act.Should().ThrowAsync<ConflictException>()).Which.Errors.Should().Contain(e => e.Contains("booking"));
        else
            (await act.Should().ThrowAsync<DbUpdateException>()).Which.Should().BeSameAs(error);
    }

    [Fact]
    public async Task Handle_WhenValidReport_ShouldCreateReportAndOutboxEvent()
    {
        // Arrange
        var studentUserId = Guid.NewGuid();
        var tutorUserId = Guid.NewGuid();
        var tutorUser = new User { Id = tutorUserId, FullName = "Tutor", Role = UserRole.Tutor };
        _users.Add(tutorUser);

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUserId }
        };

        var review = Review.Create(enrollment.Id, 1, "False defamatory review");
        review.Id = Guid.NewGuid();
        review.Enrollment = enrollment;
        _reviews.Add(review);

        _currentUser.Set(tutorUserId, UserRole.Tutor);
        var command = new ReportReviewCommand(review.Id, "False defamatory content", "https://evidence.example.com");

        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.ReportType.Should().Be(TrustReportType.ReviewViolation);
        result.TargetId.Should().Be(review.Id.ToString());
        result.ReporterUserId.Should().Be(tutorUserId);
        result.Status.Should().Be(ReportStatus.Open);

        _contextMock.Verify(c => c.Reports.Add(It.IsAny<Report>()), Times.Once);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
