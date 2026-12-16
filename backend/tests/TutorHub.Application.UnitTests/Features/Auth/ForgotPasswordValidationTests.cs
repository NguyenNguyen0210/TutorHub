using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.ForgotPassword;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.Features.Auth;

public class ForgotPasswordValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("owner@")]
    [InlineData("@example.com")]
    [InlineData("owner@example")]
    [InlineData("owner@@example.com")]
    [InlineData("owner name@example.com")]
    [InlineData("owner@example..com")]
    [InlineData("owner@-example.com")]
    [InlineData("owner@example/com")]
    public async Task InvalidEmail_IsRejectedByValidator(string? email)
    {
        var result = await new ForgotPasswordCommandValidator().ValidateAsync(new ForgotPasswordCommand(email!));
        Assert.False(result.IsValid);
        Assert.All(result.Errors, failure => Assert.Equal("Email", failure.PropertyName));
    }

    [Theory]
    [InlineData("owner@example.com")]
    [InlineData(" OWNER@EXAMPLE.COM ")]
    [InlineData("owner+reset@mail.example.com")]
    public async Task ValidEmail_IsAcceptedByValidator(string email)
    {
        Assert.True((await new ForgotPasswordCommandValidator().ValidateAsync(new ForgotPasswordCommand(email))).IsValid);
    }

    [Fact]
    public async Task ExcessiveEmailLength_IsRejected()
    {
        var result = await new ForgotPasswordCommandValidator().ValidateAsync(new ForgotPasswordCommand(new string('a', 250) + "@example.com"));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.ErrorMessage.Contains("256"));
    }

    [Fact]
    public async Task UnknownEmail_ReturnsUniformSuccessWithoutCreatingOtpOrSendingEmail()
    {
        var (handler, store, email) = CreateHandler(new List<User>());

        var result = await handler.Handle(new ForgotPasswordCommand("missing@example.com"), CancellationToken.None);

        Assert.True(result);
        store.Verify(s => s.TryAcquireOtpCooldownAsync("missing@example.com", ForgotPasswordCommandHandler.OtpCooldown, ForgotPasswordCommandHandler.MaxOtpRequestsPerHour, It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(s => s.SetOtpAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        email.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.Banned)]
    public async Task InactiveAccount_ReturnsUniformSuccessWithoutCreatingOtpOrSendingEmail(AccountStatus status)
    {
        var (handler, store, email) = CreateHandler(new List<User> { new() { Id = Guid.NewGuid(), Email = "owner@example.com", Status = status } });

        var result = await handler.Handle(new ForgotPasswordCommand("owner@example.com"), CancellationToken.None);

        Assert.True(result);
        store.Verify(s => s.SetOtpAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CooldownActive_ThrowsTooManyRequestsException()
    {
        var (handler, store, email) = CreateHandler(new List<User>(), cooldownAllowed: false);

        await Assert.ThrowsAsync<TooManyRequestsException>(() =>
            handler.Handle(new ForgotPasswordCommand("owner@example.com"), CancellationToken.None));

        store.Verify(s => s.SetOtpAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisteredEmail_IsNormalizedAndSendsOtpOnlyToAccountOwner()
    {
        var (handler, store, email) = CreateHandler(new List<User> { new() { Id = Guid.NewGuid(), Email = "owner@example.com", FullName = "Owner" } });
        string? issuedCode = null;
        store.Setup(s => s.SetOtpAsync("owner@example.com", It.IsAny<string>(), TimeSpan.FromMinutes(5), It.IsAny<CancellationToken>()))
            .Callback<string, string, TimeSpan, CancellationToken>((_, code, _, _) => issuedCode = code).Returns(Task.CompletedTask);

        Assert.True(await handler.Handle(new ForgotPasswordCommand(" OWNER@EXAMPLE.COM "), CancellationToken.None));

        Assert.Matches(@"^\d{6}$", issuedCode!);
        store.Verify(s => s.SetOtpAsync("owner@example.com", issuedCode!, TimeSpan.FromMinutes(5), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(s => s.SendEmailAsync("owner@example.com", It.IsAny<string>(), It.Is<string>(body => body.Contains(issuedCode!)), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TransientSmtpFailure_RetriesAndSucceeds()
    {
        var user = new User { Id = Guid.NewGuid(), Email = "owner@example.com", FullName = "Owner" };
        var db = new Mock<IAppDbContext>();
        db.SetupGet(d => d.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.TryAcquireOtpCooldownAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var attempts = 0;
        var email = new Mock<IEmailSender>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                attempts++;
                if (attempts < 3)
                {
                    return Task.FromException(new InvalidOperationException("SMTP transient timeout"));
                }
                return Task.CompletedTask;
            });

        var handler = new ForgotPasswordCommandHandler(
            db.Object,
            store.Object,
            NullLogger<ForgotPasswordCommandHandler>.Instance,
            email.Object,
            (_, _) => Task.CompletedTask);

        var result = await handler.Handle(new ForgotPasswordCommand(user.Email), CancellationToken.None);

        Assert.True(result);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task PersistentSmtpFailure_LogsErrorWithoutLeakingAccountStatus()
    {
        var user = new User { Id = Guid.NewGuid(), Email = "owner@example.com", FullName = "Owner" };
        var db = new Mock<IAppDbContext>();
        db.SetupGet(d => d.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { user }).Object);

        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.TryAcquireOtpCooldownAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var email = new Mock<IEmailSender>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var logger = new Mock<ILogger<ForgotPasswordCommandHandler>>();
        var handler = new ForgotPasswordCommandHandler(
            db.Object,
            store.Object,
            logger.Object,
            email.Object,
            (_, _) => Task.CompletedTask);

        var result = await handler.Handle(new ForgotPasswordCommand(user.Email), CancellationToken.None);

        Assert.True(result);
        email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        logger.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    private static (ForgotPasswordCommandHandler Handler, Mock<IPasswordResetOtpStore> Store, Mock<IEmailSender> Email) CreateHandler(
        List<User> users,
        bool cooldownAllowed = true)
    {
        var db = new Mock<IAppDbContext>();
        db.SetupGet(d => d.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        var store = new Mock<IPasswordResetOtpStore>();
        store.Setup(s => s.TryAcquireOtpCooldownAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cooldownAllowed);
        var email = new Mock<IEmailSender>();
        return (new ForgotPasswordCommandHandler(
            db.Object,
            store.Object,
            NullLogger<ForgotPasswordCommandHandler>.Instance,
            email.Object,
            (_, _) => Task.CompletedTask), store, email);
    }
}
