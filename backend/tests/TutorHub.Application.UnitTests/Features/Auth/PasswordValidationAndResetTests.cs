using System.Text;
using FluentAssertions;
using FluentValidation.TestHelper;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.ChangePassword;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Application.Features.Auth.ResetPassword;
using TutorHub.Application.Features.Auth.VerifyResetOtp;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using RefreshTokenEntity = TutorHub.Domain.Entities.RefreshToken;

namespace TutorHub.Application.UnitTests.Features.Auth;

public class PasswordValidationAndResetTests
{
    [Theory]
    [InlineData("Ab1234")]
    [InlineData("Ab12345")]
    public void ChangePassword_RejectsNewPasswordsShorterThanEightCharacters(string password)
    {
        var result = new ChangePasswordCommandValidator().TestValidate(
            new ChangePasswordCommand("OldPass123!", password));
        result.ShouldHaveValidationErrorFor(x => x.NewPassword)
            .WithErrorMessage("New password must be at least 8 characters long.");
    }

    [Fact]
    public void LegacyShortPassword_AllowsLoginAndChangeToEightCharacters()
    {
        new LoginCommandValidator().TestValidate(new LoginCommand("legacy@example.com", "Old123"))
            .ShouldNotHaveAnyValidationErrors();
        new ChangePasswordCommandValidator().TestValidate(new ChangePasswordCommand("Old123", "Ab123456"))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("Ab12345", false)]
    [InlineData("Ab123456", true)]
    [InlineData("ab123456", false)]
    [InlineData("AB123456", false)]
    [InlineData("Abcdefgh", false)]
    public void ResetPassword_RequiresEightCharactersAndExistingComplexity(string password, bool expectedValid)
    {
        var result = new ResetPasswordCommandValidator().TestValidate(
            new ResetPasswordCommand("user@example.com", "token-123", password));
        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public async Task NewPasswordValidators_RejectPasswordsExceeding72Utf8Bytes_IncludingVietnamese()
    {
        // 25 Vietnamese 'ế' chars = 75 UTF-8 bytes (> 72) even though character length is only 25.
        var vietnameseTooLong = "Aa1" + string.Concat(Enumerable.Repeat("ế", 24));
        Encoding.UTF8.GetByteCount(vietnameseTooLong).Should().Be(75);

        var registerResult = await new RegisterCommandValidator().ValidateAsync(
            new RegisterCommand("user@example.com", vietnameseTooLong, "Nguyen Van A", null, UserRole.Student));
        registerResult.IsValid.Should().BeFalse();
        registerResult.Errors.Should().Contain(e => e.ErrorMessage.Contains("72 UTF-8 bytes"));

        var changeResult = await new ChangePasswordCommandValidator().ValidateAsync(
            new ChangePasswordCommand("OldPass123!", vietnameseTooLong));
        changeResult.IsValid.Should().BeFalse();
        changeResult.Errors.Should().Contain(e => e.ErrorMessage.Contains("72 UTF-8 bytes"));

        var resetResult = await new ResetPasswordCommandValidator().ValidateAsync(
            new ResetPasswordCommand("user@example.com", "token-123", vietnameseTooLong));
        resetResult.IsValid.Should().BeFalse();
        resetResult.Errors.Should().Contain(e => e.ErrorMessage.Contains("72 UTF-8 bytes"));
    }

    [Fact]
    public async Task LegacyLongPasswords_AreStillAllowedForLoginAndCurrentPasswordOnChangePassword()
    {
        var legacyLongPassword = new string('a', 90);

        var loginResult = await new LoginCommandValidator().ValidateAsync(
            new LoginCommand("legacy@example.com", legacyLongPassword));
        loginResult.IsValid.Should().BeTrue();

        var changeResult = await new ChangePasswordCommandValidator().ValidateAsync(
            new ChangePasswordCommand(legacyLongPassword, "NewShortPass1!"));
        changeResult.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyResetOtp_Generates256BitHexResetToken()
    {
        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.VerifyAndConsumeOtpAsync("owner@example.com", "123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(OtpVerificationStatus.Success);

        string? storedToken = null;
        store.Setup(s => s.SetResetTokenAsync("owner@example.com", It.IsAny<string>(), TimeSpan.FromMinutes(10), It.IsAny<CancellationToken>()))
            .Callback<string, string, TimeSpan, CancellationToken>((_, t, _, _) => storedToken = t)
            .Returns(Task.CompletedTask);

        var handler = new VerifyResetOtpCommandHandler(store.Object);
        var token = await handler.Handle(new VerifyResetOtpCommand(" OWNER@EXAMPLE.COM ", "123456"), CancellationToken.None);

        token.Should().Be(storedToken);
        token.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Theory]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.Banned)]
    public async Task ResetPassword_WhenAccountIsNotActive_RejectsWithoutChangingPasswordOrSessions(AccountStatus status)
    {
        var user = new UserBuilder().WithEmail("blocked@example.com").WithStatus(status).Build();
        user.PasswordHash = "$2a$12$originalhash";
        user.AccessFailedCount = 4;
        user.TokenVersion = 3;

        var db = new Mock<IAppDbContext>();
        db.SetupGet(d => d.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.ValidateAndConsumeResetTokenAsync("blocked@example.com", "valid-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var hasher = new Mock<IPasswordHasher>();
        var handler = new ResetPasswordCommandHandler(db.Object, StubClock.Instance, hasher.Object, store.Object);

        var act = () => handler.Handle(new ResetPasswordCommand("blocked@example.com", "valid-token", "NewPass123!"), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        user.PasswordHash.Should().Be("$2a$12$originalhash");
        user.AccessFailedCount.Should().Be(4);
        user.TokenVersion.Should().Be(3);
        db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResetPassword_WhenActiveLockedOutUser_ResetsFailedLoginAndRevokesSessions()
    {
        var now = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var clock = new StubClock(now);

        var user = new UserBuilder().WithEmail("locked@example.com").WithStatus(AccountStatus.Active).Build();
        user.AccessFailedCount = 4;
        user.LockoutEndAt = now.AddMinutes(10);
        user.TokenVersion = 2;

        var activeToken = new RefreshTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = "hash-1",
            ExpiresAt = now.AddDays(5),
            CreatedAt = now.AddHours(-1)
        };
        var notifications = new List<Notification>();
        var emailDeliveries = new List<EmailDelivery>();

        var db = new Mock<IAppDbContext>();
        db.SetupGet(d => d.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);
        db.SetupGet(d => d.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(new List<RefreshTokenEntity> { activeToken }).Object);
        db.SetupGet(d => d.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        db.SetupGet(d => d.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailDeliveries).Object);
        db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.ValidateAndConsumeResetTokenAsync("locked@example.com", "valid-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword("NewStrongPass1!")).Returns("$2a$12$newhash");

        var handler = new ResetPasswordCommandHandler(db.Object, clock, hasher.Object, store.Object);
        var result = await handler.Handle(new ResetPasswordCommand("LOCKED@example.com", "valid-token", "NewStrongPass1!"), CancellationToken.None);

        result.Should().BeTrue();
        user.PasswordHash.Should().Be("$2a$12$newhash");
        user.TokenVersion.Should().Be(3);
        user.AccessFailedCount.Should().Be(0);
        user.LockoutEndAt.Should().BeNull();
        activeToken.RevokedAt.Should().Be(now);
        notifications.Should().ContainSingle(n => n.Type == "PasswordReset");
        emailDeliveries.Should().ContainSingle(e => e.ToEmail == user.Email);
    }
}
