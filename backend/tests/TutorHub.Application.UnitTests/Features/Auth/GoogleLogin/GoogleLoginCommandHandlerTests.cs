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

public class GoogleLoginCommandHandlerTests
{
    private readonly RecordingEmailSender _email = new();
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IJwtService> _jwtServiceMock = new();
    private readonly Mock<IGoogleTokenVerifier> _verifierMock = new();
    private readonly InMemoryLoginLockoutStore _lockoutStore = new(StubClock.Instance);

    private readonly List<User> _users = [];
    private readonly List<StudentProfile> _studentProfiles = [];
    private readonly List<Wallet> _wallets = [];
    private readonly List<ExternalLogin> _externalLogins = [];
    private readonly List<RefreshToken> _refreshTokens = [];
    private readonly List<Notification> _notifications = [];

    private readonly GoogleLoginCommandHandler _handler;

    public GoogleLoginCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(_users).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(_studentProfiles).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(_wallets).Object);
        _contextMock.Setup(c => c.ExternalLogins).Returns(MockDbSetHelper.CreateMockDbSet(_externalLogins).Object);
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(_refreshTokens).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(_notifications).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("$2a$12$random-hash");
        _jwtServiceMock.Setup(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>())).Returns("jwt-access");
        _jwtServiceMock.Setup(j => j.GenerateRefreshToken()).Returns("raw-refresh");

        var authSessionService = new AuthSessionService(
            _contextMock.Object,
            _jwtServiceMock.Object,
            new StubRefreshTokenHasher(),
            Microsoft.Extensions.Options.Options.Create(new AuthTokenLifetimeOptions()));

        _handler = new GoogleLoginCommandHandler(
            _email.CreateService(_contextMock.Object),
            _contextMock.Object,
            StubClock.Instance,
            _passwordHasherMock.Object,
            authSessionService,
            _verifierMock.Object,
            _lockoutStore);
    }

    [Fact]
    public async Task FirstTimeLogin_WithoutRole_ReturnsRegistrationRequiredConflictWithoutCreatingUser()
    {
        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-new", "new@example.com", "New User", null));

        var act = () => _handler.Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch($"*{GoogleLoginCommandHandler.RegistrationRequiredCode}*");
        _users.Should().BeEmpty();
        _studentProfiles.Should().BeEmpty();
        _wallets.Should().BeEmpty();
        _externalLogins.Should().BeEmpty();
        _refreshTokens.Should().BeEmpty();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FirstTimeLogin_WithStudentRole_CreatesProfileAndExternalLogin()
    {
        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-1", "new@example.com", "New Student", "https://pic"));

        var result = await _handler.Handle(new GoogleLoginCommand("id-token", "Student"), CancellationToken.None);
        _notifications.Should().ContainSingle(n => n.Type == "Welcome");
        _email.Sent.Should().ContainSingle(m => m.ToEmail == "new@example.com");

        result.AccessToken.Should().Be("jwt-access");
        result.User.Role.Should().Be("Student");
        _users.Should().ContainSingle(u => u.Email == "new@example.com" && u.Role == UserRole.Student);
        _studentProfiles.Should().ContainSingle();
        _wallets.Should().ContainSingle(w => w.StudentProfileId == _studentProfiles[0].Id);
        _externalLogins.Should().ContainSingle(l => l.Provider == ExternalAuthProvider.Google && l.ProviderUserId == "sub-1");
        _refreshTokens.Should().ContainSingle(t => t.TokenHash == "hash:raw-refresh");
    }

    [Fact]
    public async Task FirstTimeLogin_WithTutorRole_CreatesTutorUserWithoutStudentProfile()
    {
        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-tutor", "tutor@example.com", "Aspiring Tutor", null));

        var result = await _handler.Handle(new GoogleLoginCommand("id-token", "Tutor"), CancellationToken.None);

        result.User.Role.Should().Be("Tutor");
        _users.Should().ContainSingle(u => u.Email == "tutor@example.com" && u.Role == UserRole.Tutor);
        _studentProfiles.Should().BeEmpty();
        _wallets.Should().BeEmpty();
        _externalLogins.Should().ContainSingle(l => l.ProviderUserId == "sub-tutor");
    }

    [Fact]
    public async Task Validator_RejectsAdminRole()
    {
        var result = await new GoogleLoginCommandValidator().ValidateAsync(new GoogleLoginCommand("id-token", "Admin"));
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ReturningLinkedUser_AuthenticatesBySubAndResetsFailedLogin()
    {
        var user = new UserBuilder().WithEmail("linked@example.com").WithRole(UserRole.Student).Build();
        _lockoutStore.SetState(user.Id, 2);
        _users.Add(user);

        var link = new ExternalLogin
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Provider = ExternalAuthProvider.Google,
            ProviderUserId = "sub-linked",
            EmailAtLinkTime = "linked@example.com",
            CreatedAt = DateTime.UtcNow.AddDays(-5),
            LastLoginAt = DateTime.UtcNow.AddDays(-1)
        };
        _externalLogins.Add(link);

        // Even if the Google email changed, matching by sub still resolves the linked account.
        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-linked", "changed-email@example.com", "Linked User", null));

        var result = await _handler.Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);
        _notifications.Should().BeEmpty();
        _email.Sent.Should().BeEmpty();

        result.User.Id.Should().Be(user.Id);
        (await _lockoutStore.GetStateAsync(user.Id)).AccessFailedCount.Should().Be(0);
        _users.Should().HaveCount(1);
        _externalLogins.Should().HaveCount(1);
    }

    [Fact]
    public async Task ExistingLocalEmail_DoesNotAutoLink_ReturnsAccountLinkRequiredConflict()
    {
        var localUser = new UserBuilder().WithEmail("local@example.com").WithRole(UserRole.Student).Build();
        _users.Add(localUser);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-new", "local@example.com", "Local User", null));

        var act = () => _handler.Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch($"*{GoogleLoginCommandHandler.AccountLinkRequiredCode}*");
        _externalLogins.Should().BeEmpty();
        _refreshTokens.Should().BeEmpty();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExistingAdminEmail_IsForbiddenFromGoogleLinking()
    {
        var admin = new UserBuilder().WithEmail("admin@example.com").WithRole(UserRole.Admin).Build();
        _users.Add(admin);

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-admin", "admin@example.com", "Admin", null));

        var act = () => _handler.Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        _externalLogins.Should().BeEmpty();
    }

    [Theory]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.Banned)]
    public async Task LinkedDisabledAccount_IsRejectedWithoutIssuingTokens(AccountStatus status)
    {
        var user = new UserBuilder().WithEmail("disabled@example.com").WithStatus(status).Build();
        _users.Add(user);
        _externalLogins.Add(new ExternalLogin
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Provider = ExternalAuthProvider.Google,
            ProviderUserId = "sub-disabled"
        });

        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-disabled", "disabled@example.com", "Disabled", null));

        var act = () => _handler.Handle(new GoogleLoginCommand("id-token"), CancellationToken.None);

        await act.Should().ThrowAsync<UnauthorizedException>();
        _refreshTokens.Should().BeEmpty();
    }

    [Fact]
    public async Task ConcurrentFirstLogin_UniqueConstraintViolationMapsToConflict()
    {
        _verifierMock.Setup(v => v.VerifyAsync("id-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GoogleUserIdentity("sub-race", "race@example.com", "Race User", null));
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException(
                "duplicate",
                new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex)));

        var act = () => _handler.Handle(new GoogleLoginCommand("id-token", "Student"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }
}
