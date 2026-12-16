using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Options;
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
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;
using RefreshTokenEntity = TutorHub.Domain.Entities.RefreshToken;
using TutorHub.Application.Options;

namespace TutorHub.Application.UnitTests.Features.Auth.Login;

public class LoginCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IJwtService> _jwtServiceMock = new();
    private readonly LoginCommandHandler _handler;

    public LoginCommandHandlerTests()
    {
        _handler = new LoginCommandHandler(
            _contextMock.Object,
            StubClock.Instance,
            _passwordHasherMock.Object,
            _jwtServiceMock.Object,
            new StubRefreshTokenHasher(),
            Microsoft.Extensions.Options.Options.Create(new AuthTokenLifetimeOptions()),
            Microsoft.Extensions.Options.Options.Create(new AuthLockoutOptions()), NoOpTransactionLock.Instance);
    }

    [Fact]
    public async Task Handle_WhenCredentialsAreValid_ShouldReturnTokenResponseAndAddRefreshToken()
    {
        // Arrange
        const string rawPassword = "SecurePassword123!";
        var user = new UserBuilder()
            .WithEmail("student@example.com")
            .WithFullName("Nguyen Van A")
            .WithRole(UserRole.Student)
            .Build();

        var usersList = new List<User> { user };
        var refreshTokensList = new List<RefreshTokenEntity>();

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(refreshTokensList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(rawPassword, user.PasswordHash))
            .Returns(true);

        _jwtServiceMock
            .Setup(j => j.GenerateAccessToken(user, It.IsAny<Guid?>(), It.IsAny<Guid?>()))
            .Returns("mocked-jwt-access-token");

        _jwtServiceMock
            .Setup(j => j.GenerateRefreshToken())
            .Returns("mocked-refresh-token-string");

        var command = new LoginCommand("student@example.com", rawPassword);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.AccessToken.Should().Be("mocked-jwt-access-token");
        result.RefreshToken.Should().Be("mocked-refresh-token-string");
        result.TokenType.Should().Be("Bearer");
        result.User.Id.Should().Be(user.Id);
        result.User.Email.Should().Be(user.Email);
        result.User.FullName.Should().Be(user.FullName);

        // the raw token goes back to the client; only its hash is persisted.
        refreshTokensList.Should().ContainSingle(t =>
            t.UserId == user.Id && t.TokenHash == "hash:mocked-refresh-token-string");
        refreshTokensList.Should().NotContain(t => t.TokenHash == "mocked-refresh-token-string");
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenUserDoesNotExist_ShouldThrowUnauthorizedException()
    {
        // Arrange
        var usersList = new List<User>();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        var command = new LoginCommand("nonexistent@example.com", "Password123!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<UnauthorizedException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ex.Which.Errors.Should().Contain("Invalid email or password.");

        // Timing equalization: unknown emails still run a dummy hash check, without touching DB writes.
        _passwordHasherMock.Verify(h => h.VerifyPassword("Password123!", LoginCommandHandler.DummyPasswordHash), Times.Once);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenPasswordIsIncorrect_ShouldThrowUnauthorizedException()
    {
        // Arrange
        var user = new UserBuilder().WithEmail("user@example.com").Build();
        var usersList = new List<User> { user };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("WrongPassword", user.PasswordHash))
            .Returns(false);

        var command = new LoginCommand("user@example.com", "WrongPassword");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<UnauthorizedException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ex.Which.Errors.Should().Contain("Invalid email or password.");

        _jwtServiceMock.Verify(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()), Times.Never);

        // the failed attempt must be persisted before the exception is thrown,
        // otherwise the lockout threshold could never be reached.
        user.AccessFailedCount.Should().Be(1);
        user.LockoutEndAt.Should().BeNull();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenUserIsSuspended_ShouldThrowUnauthorizedException()
    {
        // Arrange
        var suspendedUser = new UserBuilder()
            .WithEmail("suspended@example.com")
            .WithStatus(AccountStatus.Suspended)
            .Build();

        var usersList = new List<User> { suspendedUser };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("Password123!", suspendedUser.PasswordHash))
            .Returns(true);

        var command = new LoginCommand("suspended@example.com", "Password123!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<UnauthorizedException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ex.Which.Errors.Should().Contain("Your account has been suspended. Please contact support.");

        _jwtServiceMock.Verify(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()), Times.Never);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenUserIsBanned_ShouldThrowUnauthorizedException()
    {
        // Arrange
        var bannedUser = new UserBuilder()
            .WithEmail("banned@example.com")
            .WithStatus(AccountStatus.Banned)
            .Build();

        var usersList = new List<User> { bannedUser };

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("Password123!", bannedUser.PasswordHash))
            .Returns(true);

        var command = new LoginCommand("banned@example.com", "Password123!");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<UnauthorizedException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ex.Which.Errors.Should().Contain("Your account has been banned.");

        _jwtServiceMock.Verify(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()), Times.Never);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // account lockout through the login handler.
    [Fact]
    public async Task Handle_WhenAccountIsLockedOut_ShouldRejectWithoutVerifyingThePassword()
    {
        // Arrange
        var lockedUser = new UserBuilder().WithEmail("locked@example.com").Build();
        lockedUser.LockoutEndAt = StubClock.Instance.UtcNow.AddMinutes(10);

        _contextMock.Setup(c => c.Users)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { lockedUser }).Object);

        // Act
        var act = () => _handler.Handle(new LoginCommand("locked@example.com", "Password123!"), CancellationToken.None);

        // Assert: the generic message plus the skipped password check keep the response
        // indistinguishable from a wrong password, so it cannot be used to enumerate accounts.
        var ex = await act.Should().ThrowAsync<UnauthorizedException>();
        ex.Which.Errors.Should().Contain("Invalid email or password.");

        // Timing equalization: locked accounts verify against the dummy hash (never the real hash).
        _passwordHasherMock.Verify(h => h.VerifyPassword("Password123!", LoginCommandHandler.DummyPasswordHash), Times.Once);
        _passwordHasherMock.Verify(h => h.VerifyPassword(It.IsAny<string>(), lockedUser.PasswordHash), Times.Never);
        _jwtServiceMock.Verify(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()), Times.Never);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheLockoutHasExpired_ShouldAuthenticateAndClearTheCounters()
    {
        // Arrange
        const string rawPassword = "SecurePassword123!";
        var user = new UserBuilder().WithEmail("expired-lockout@example.com").Build();
        user.LockoutEndAt = StubClock.Instance.UtcNow.AddMinutes(-1);
        user.AccessFailedCount = 2;

        var refreshTokensList = new List<RefreshTokenEntity>();

        _contextMock.Setup(c => c.Users)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);
        _contextMock.Setup(c => c.RefreshTokens)
            .Returns(MockDbSetHelper.CreateMockDbSet(refreshTokensList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(rawPassword, user.PasswordHash))
            .Returns(true);

        _jwtServiceMock
            .Setup(j => j.GenerateAccessToken(user, It.IsAny<Guid?>(), It.IsAny<Guid?>()))
            .Returns("mocked-jwt-access-token");

        _jwtServiceMock
            .Setup(j => j.GenerateRefreshToken())
            .Returns("mocked-refresh-token-string");

        // Act
        var result = await _handler.Handle(
            new LoginCommand("expired-lockout@example.com", rawPassword), CancellationToken.None);

        // Assert
        result.AccessToken.Should().Be("mocked-jwt-access-token");
        user.AccessFailedCount.Should().Be(0);
        user.LockoutEndAt.Should().BeNull();
    }
}
