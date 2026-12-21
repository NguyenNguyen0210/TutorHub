using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Admin.TutorApplications.RejectTutorApplication;

public class RejectTutorApplicationCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IAuditLogService> _auditLogMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly RejectTutorApplicationCommandHandler _handler;

    public RejectTutorApplicationCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        _handler = new RejectTutorApplicationCommandHandler(new RecordingEmailSender().CreateService(_contextMock.Object), _contextMock.Object, _currentUser, _auditLogMock.Object);
    }

    [Fact]
    public async Task Handle_PendingApplication_WithReason_ShouldSetRejected()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            Bio = "Short bio",
            Education = "Incomplete degree",
            ExperienceYears = 0,
            SubmittedAt = DateTime.UtcNow
        };

        var applicationsList = new List<TutorApplication> { pendingApp };
        var tutorProfilesList = new List<TutorProfile>();
        var walletsList = new List<Wallet>();

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(applicationsList).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(tutorProfilesList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(walletsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new RejectTutorApplicationCommand(pendingApp.Id, "Missing verified diplomas and credentials.");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(TutorApplicationStatus.Rejected.ToString());
        result.RejectionReason.Should().Be("Missing verified diplomas and credentials.");

        pendingApp.Status.Should().Be(TutorApplicationStatus.Rejected);
        pendingApp.RejectionReason.Should().Be("Missing verified diplomas and credentials.");
        pendingApp.ReviewedByAdminId.Should().Be(adminId);
        pendingApp.ReviewedAt.Should().NotBeNull();

        // Invariant: Rejection MUST NEVER create TutorProfile or Wallet
        tutorProfilesList.Should().BeEmpty();
        walletsList.Should().BeEmpty();

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _auditLogMock.Verify(a => a.LogAsync(
            "TutorApplicationRejected",
            "TutorApplication",
            pendingApp.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            null,
            null,
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ApplicationNotFound_ShouldThrowNotFoundException()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var applicationsList = new List<TutorApplication>();

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(applicationsList).Object);

        var command = new RejectTutorApplicationCommand(Guid.NewGuid(), "Some reason");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Handle_EmptyOrWhitespaceReason_ShouldThrowInvalidOperationException(string? reason)
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            Bio = "Bio",
            Education = "Edu",
            ExperienceYears = 1,
            SubmittedAt = DateTime.UtcNow
        };

        var applicationsList = new List<TutorApplication> { pendingApp };
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(applicationsList).Object);

        var command = new RejectTutorApplicationCommand(pendingApp.Id, reason!);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Rejection reason is required*");

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AlreadyApprovedApplication_ShouldThrowInvalidOperationException()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var approvedApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            Bio = "Bio",
            Education = "Edu",
            ExperienceYears = 5,
            SubmittedAt = DateTime.UtcNow
        };
        approvedApp.Approve(adminId);

        var applicationsList = new List<TutorApplication> { approvedApp };
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(applicationsList).Object);

        var command = new RejectTutorApplicationCommand(approvedApp.Id, "Attempt to reject approved app");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Only Pending applications can be rejected*");

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenStatusConcurrencyTokenConflicts_ShouldThrowConflictException()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var user = new UserBuilder().WithRole(UserRole.Student).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            Bio = "Bio",
            Education = "Edu",
            ExperienceYears = 2,
            SubmittedAt = DateTime.UtcNow
        };

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { pendingApp }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("Concurrent status update"));

        var act = () => _handler.Handle(new RejectTutorApplicationCommand(pendingApp.Id, "Incomplete docs"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }
}
