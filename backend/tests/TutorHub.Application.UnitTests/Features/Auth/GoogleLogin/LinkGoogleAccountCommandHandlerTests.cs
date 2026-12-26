using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Features.Auth.GoogleLogin;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;

namespace TutorHub.Application.UnitTests.Features.Auth.GoogleLogin;

using TutorHub.Domain.Entities;

public class LinkGoogleAccountCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IJwtService> _jwtServiceMock = new();
    private readonly Mock<IGoogleTokenVerifier> _verifierMock = new();
    private readonly InMemoryLoginLockoutStore _lockoutStore = new(StubClock.Instance);

    private readonly List<User> _users = [];
    private readonly List<ExternalLogin> _externalLogins = [];
    private readonly List<RefreshToken> _refreshTokens = [];

    private readonly LinkGoogleAccountCommandHandler _handler;

    public LinkGoogleAccountCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(_users).Object);
        _contextMock.Setup(c => c.ExternalLogins).Returns(MockDbSetHelper.CreateMockDbSet(_externalLogins).Object);
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(_refreshTokens).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _jwtServiceMock.Setup(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>())).Returns("jwt-access");
        _jwtServiceMock.Setup(j => j.GenerateRefreshToken()).Returns("raw-refresh");

        var authSessionService = new AuthSessionService(
            _contextMock.Object,
            _jwtServiceMock.Object,
            new StubRefreshTokenHasher(),
            Microsoft.Extensions.Options.Options.Create(new AuthTokenLifetimeOptions()));

        _handler = new LinkGoogleAccountCommandHandler(
            _contextMock.Object,
            StubClock.Instance,
            _passwordHasherMock.Object,
            authSessionService,
            _verifierMock.Object,
            _lockoutStore,
            Microsoft.Extensions.Options.Options.Create(new AuthLockoutOptions()));
    }

    [Fact]
    public async Task ValidPassword_LinksGoogleAndPreservesExistingPasswordHash()
    {
        var user = new UserBuilder().WithEmail("local@example.com").WithRole(UserRole.Student).Build();
        user.PasswordHash = "$2a$12$existing-password-hash";
        _lockoutStore.SetState(user.Id, 2);
        _users.Add(user);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-123", "local@example.com", "Local", null));
        _passwordHasherMock.Setup(h => h.VerifyPassword("MySecretPass1!", user.PasswordHash)).Returns(true);

        var result = await _handler.Handle(new LinkGoogleAccountCommand("id-token", "MySecretPass1!"), CancellationToken.None);

        result.AccessToken.Should().Be("jwt-access");
        user.PasswordHash.Should().Be("$2a$12$existing-password-hash");
        (await _lockoutStore.GetStateAsync(user.Id)).AccessFailedCount.Should().Be(0);
        _externalLogins.Should().ContainSingle(l => l.UserId == user.Id && l.ProviderUserId == "sub-123");
        _refreshTokens.Should().ContainSingle();
    }

    [Fact]
    public async Task WrongPassword_IncrementsFailedLoginAndDoesNotLink()
    {
        var user = new UserBuilder().WithEmail("local@example.com").WithRole(UserRole.Student).Build();
        _users.Add(user);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-123", "local@example.com", "Local", null));
        _passwordHasherMock.Setup(h => h.VerifyPassword("WrongPass", user.PasswordHash)).Returns(false);

        var act = () => _handler.Handle(new LinkGoogleAccountCommand("id-token", "WrongPass"), CancellationToken.None);

        await act.Should().ThrowAsync<UnauthorizedException>();
        (await _lockoutStore.GetStateAsync(user.Id)).AccessFailedCount.Should().Be(1);
        _externalLogins.Should().BeEmpty();
        _refreshTokens.Should().BeEmpty();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AdminAccount_IsForbiddenFromLinking()
    {
        var admin = new UserBuilder().WithEmail("admin@example.com").WithRole(UserRole.Admin).Build();
        _users.Add(admin);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-admin", "admin@example.com", "Admin", null));

        var act = () => _handler.Handle(new LinkGoogleAccountCommand("id-token", "AdminPass1!"), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        _externalLogins.Should().BeEmpty();
    }

    [Fact]
    public async Task GoogleSubAlreadyLinkedToAnotherAccount_ThrowsConflict()
    {
        var userA = new UserBuilder().WithEmail("usera@example.com").WithRole(UserRole.Student).Build();
        var userB = new UserBuilder().WithEmail("userb@example.com").WithRole(UserRole.Student).Build();
        _users.AddRange([userA, userB]);
        _externalLogins.Add(new ExternalLogin
        {
            Id = Guid.NewGuid(),
            UserId = userB.Id,
            Provider = ExternalAuthProvider.Google,
            ProviderUserId = "sub-owned-by-b"
        });

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-owned-by-b", "usera@example.com", "User A", null));
        _passwordHasherMock.Setup(h => h.VerifyPassword("PassA1!", userA.PasswordHash)).Returns(true);

        var act = () => _handler.Handle(new LinkGoogleAccountCommand("id-token", "PassA1!"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
        _externalLogins.Should().ContainSingle(l => l.UserId == userB.Id);
    }

    [Fact]
    public async Task ConcurrentLink_UniqueConstraintViolationMapsToConflict()
    {
        var user = new UserBuilder().WithEmail("local@example.com").WithRole(UserRole.Student).Build();
        _users.Add(user);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-race", "local@example.com", "Local", null));
        _passwordHasherMock.Setup(h => h.VerifyPassword("MySecretPass1!", user.PasswordHash)).Returns(true);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException(
                "duplicate",
                new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex)));

        var act = () => _handler.Handle(new LinkGoogleAccountCommand("id-token", "MySecretPass1!"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }
}
