using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Auth.Logout;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Auth.Logout;

public class LogoutCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly LogoutCommandHandler _handler;

    public LogoutCommandHandlerTests()
    {
        _handler = new LogoutCommandHandler(_contextMock.Object, StubClock.Instance, new StubRefreshTokenHasher());
    }

    [Fact]
    public async Task Handle_ShouldRevokeTokenAndSave_WhenActiveTokenExists()
    {
        // Arrange
        var token = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = "hash:active-logout-token",
            ExpiresAt = DateTime.UtcNow.AddDays(5),
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            RevokedAt = null
        };

        var tokensList = new List<Domain.Entities.RefreshToken> { token };
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(tokensList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new LogoutCommand("active-logout-token");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().BeTrue();
        token.RevokedAt.Should().NotBeNull();
        token.RevocationReason.Should().Be(Domain.Enums.RevocationReason.LoggedOut);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ShouldReturnTrueWithoutSaving_WhenTokenIsAlreadyRevoked()
    {
        // Arrange
        var revokedToken = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = "hash:already-revoked-token",
            ExpiresAt = DateTime.UtcNow.AddDays(5),
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            RevokedAt = DateTime.UtcNow.AddDays(-1)
        };

        var tokensList = new List<Domain.Entities.RefreshToken> { revokedToken };
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(tokensList).Object);

        var command = new LogoutCommand("already-revoked-token");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().BeTrue();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ShouldThrowNotFoundException_WhenTokenDoesNotExist()
    {
        // Arrange
        var tokensList = new List<Domain.Entities.RefreshToken>();
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(tokensList).Object);

        var command = new LogoutCommand("nonexistent-token");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<NotFoundException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UsesInjectedClockForExpiryCheck_AndLeavesOtherDeviceTokensActive()
    {
        var userId = Guid.NewGuid();
        var clockNow = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        var fixedClock = new StubClock(clockNow);
        var handler = new LogoutCommandHandler(_contextMock.Object, fixedClock, new StubRefreshTokenHasher());

        var expiredRelativeToClock = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash:clock-expired-token",
            ExpiresAt = clockNow.AddMinutes(-1),
            CreatedAt = clockNow.AddDays(-7),
            RevokedAt = null
        };
        var otherDeviceActive = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash:other-device-token",
            ExpiresAt = clockNow.AddDays(5),
            CreatedAt = clockNow.AddDays(-1),
            RevokedAt = null
        };

        var tokensList = new List<Domain.Entities.RefreshToken> { expiredRelativeToClock, otherDeviceActive };
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(tokensList).Object);

        var result = await handler.Handle(new LogoutCommand("clock-expired-token"), CancellationToken.None);

        result.Should().BeTrue();
        expiredRelativeToClock.RevokedAt.Should().BeNull();
        otherDeviceActive.RevokedAt.Should().BeNull();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ShouldReturnTrue_WhenTokenWasRevokedConcurrently()
    {
        var token = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = "hash:concurrent-logout-token",
            ExpiresAt = DateTime.UtcNow.AddDays(5),
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            RevokedAt = null
        };

        _contextMock.Setup(c => c.RefreshTokens)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<Domain.Entities.RefreshToken> { token }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("Concurrent revocation"));

        var result = await _handler.Handle(new LogoutCommand("concurrent-logout-token"), CancellationToken.None);

        result.Should().BeTrue();
    }
}
