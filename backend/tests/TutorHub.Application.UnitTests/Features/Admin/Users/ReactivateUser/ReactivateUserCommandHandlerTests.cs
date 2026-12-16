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
using TutorHub.Application.Features.Users.ReactivateUser;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Admin.Users.ReactivateUser;

public class ReactivateUserCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IAuditLogService> _auditLogServiceMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly ReactivateUserCommandHandler _handler;

    public ReactivateUserCommandHandlerTests()
    {
        _handler = new ReactivateUserCommandHandler(_contextMock.Object, StubClock.Instance, _auditLogServiceMock.Object, _currentUser);
    }

    [Fact]
    public async Task Handle_ShouldReactivateSuspendedUser_AndCreateAuditLog()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var suspendedUser = new UserBuilder()
            .WithRole(UserRole.Student)
            .WithStatus(AccountStatus.Suspended)
            .Build();

        var usersList = new List<User> { suspendedUser };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new ReactivateUserCommand(suspendedUser.Id);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(AccountStatus.Active);
        suspendedUser.Status.Should().Be(AccountStatus.Active);

        // Central Audit Trail check
        _auditLogServiceMock.Verify(a => a.LogAsync(
            "USER_REACTIVATED",
            "User",
            suspendedUser.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ShouldThrowConflict_WhenUserIsActive()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var activeUser = new UserBuilder()
            .WithRole(UserRole.Student)
            .WithStatus(AccountStatus.Active)
            .Build();

        var usersList = new List<User> { activeUser };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        var command = new ReactivateUserCommand(activeUser.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Cannot reactivate account with status 'Active'*");

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ShouldThrowConflict_WhenUserIsBanned()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var bannedUser = new UserBuilder()
            .WithRole(UserRole.Student)
            .WithStatus(AccountStatus.Banned)
            .Build();

        var usersList = new List<User> { bannedUser };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        var command = new ReactivateUserCommand(bannedUser.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Cannot reactivate account with status 'Banned'*");

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ShouldThrowNotFound_WhenUserDoesNotExist()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var nonExistentUserId = Guid.NewGuid();
        var usersList = new List<User>();

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        var command = new ReactivateUserCommand(nonExistentUserId);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTargetIsTutor_ShouldInvalidateTutorAndServiceCaches()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid() };
        var serviceId = Guid.NewGuid();
        tutorProfile.Services.Add(new Service { Id = serviceId, TutorProfileId = tutorProfile.Id });
        var targetUser = new UserBuilder().WithRole(UserRole.Tutor).WithStatus(AccountStatus.Suspended).Build();
        targetUser.TutorProfile = tutorProfile;

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { targetUser }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var tutorCache = new Mock<ITutorProfileCacheService>();
        var serviceCache = new Mock<IServiceDetailCacheService>();
        var handler = new ReactivateUserCommandHandler(
            _contextMock.Object, StubClock.Instance, _auditLogServiceMock.Object, _currentUser,
            tutorCache.Object, serviceCache.Object);

        await handler.Handle(new ReactivateUserCommand(targetUser.Id), CancellationToken.None);

        tutorCache.Verify(c => c.InvalidateTutorProfileAsync(tutorProfile.Id, It.IsAny<CancellationToken>()), Times.Once);
        serviceCache.Verify(c => c.InvalidateServiceDetailAsync(serviceId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
