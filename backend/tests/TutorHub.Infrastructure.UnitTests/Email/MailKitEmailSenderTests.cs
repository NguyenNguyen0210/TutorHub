using FluentAssertions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Moq;
using TutorHub.Infrastructure.Email;
using TutorHub.Application.Common.Email;
using TutorHub.Domain.Enums;
using Xunit;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Infrastructure.UnitTests.Email;

public class MailKitEmailSenderTests
{
    private readonly Mock<ISmtpClient> _smtpClientMock = new();
    private readonly SmtpOptions _options = new()
    {
        Host = "smtp.test.com",
        Port = 587,
        UseSsl = false,
        FromAddress = "noreply@tutorhub.vn",
        FromDisplayName = "TutorHub Test",
        UserName = "user@test.com",
        Password = "secretpassword"
    };

    [Fact]
    public async Task SendEmailAsync_ConnectsAuthenticatesAndSendsMessage()
    {
        // Arrange
        MimeMessage? capturedMessage = null;
        _smtpClientMock
            .Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()))
            .Callback<MimeMessage, CancellationToken, ITransferProgress>((m, _, _) => capturedMessage = m)
            .ReturnsAsync("250 OK");

        var sender = new MailKitEmailSender(
            Microsoft.Extensions.Options.Options.Create(_options),
            NullLogger<MailKitEmailSender>.Instance,
            () => _smtpClientMock.Object);

        // Act
        await sender.SendEmailAsync("student@test.com", "Test Subject", "Hello World!", "corr-123");

        // Assert
        _smtpClientMock.Verify(c => c.ConnectAsync("smtp.test.com", 587, SecureSocketOptions.StartTls, It.IsAny<CancellationToken>()), Times.Once);
        _smtpClientMock.Verify(c => c.AuthenticateAsync("user@test.com", "secretpassword", It.IsAny<CancellationToken>()), Times.Once);
        _smtpClientMock.Verify(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()), Times.Once);
        _smtpClientMock.Verify(c => c.DisconnectAsync(true, It.IsAny<CancellationToken>()), Times.Once);

        capturedMessage.Should().NotBeNull();
        capturedMessage!.To.Mailboxes.Single().Address.Should().Be("student@test.com");
        capturedMessage.From.Mailboxes.Single().Address.Should().Be("noreply@tutorhub.vn");
        capturedMessage.Subject.Should().Be("Test Subject");
        capturedMessage.TextBody.Should().Be("Hello World!");
        capturedMessage.Headers["X-Correlation-ID"].Should().Be("corr-123");
        capturedMessage.MessageId.Should().Be("corr-123@tutorhub.vn");
    }

    [Fact]
    public async Task SendEmailAsync_WithoutCredentials_DoesNotAuthenticate()
    {
        // Arrange
        _options.UserName = null;
        _options.Password = null;

        var sender = new MailKitEmailSender(
            Microsoft.Extensions.Options.Options.Create(_options),
            NullLogger<MailKitEmailSender>.Instance,
            () => _smtpClientMock.Object);

        // Act
        await sender.SendEmailAsync("student@test.com", "Test Subject", "Plain text message");

        // Assert
        _smtpClientMock.Verify(c => c.ConnectAsync("smtp.test.com", 587, SecureSocketOptions.StartTls, It.IsAny<CancellationToken>()), Times.Once);
        _smtpClientMock.Verify(c => c.AuthenticateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _smtpClientMock.Verify(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()), Times.Once);
        _smtpClientMock.Verify(c => c.DisconnectAsync(true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(465, true, SecureSocketOptions.SslOnConnect)]
    [InlineData(2465, true, SecureSocketOptions.SslOnConnect)]
    [InlineData(587, false, SecureSocketOptions.StartTls)]
    [InlineData(2587, false, SecureSocketOptions.StartTls)]
    [InlineData(25, false, SecureSocketOptions.StartTls)]
    public async Task Resend_UsesEncryptedSmtpAndPreservesApiKey(int port, bool useSsl, SecureSocketOptions transport)
    {
        _options.Host = "smtp.resend.com";
        _options.Port = port;
        _options.UseSsl = useSsl;
        _options.UserName = "resend";
        _options.Password = "re_test_key_with_underscores";
        _options.FromAddress = "no-reply@tutorhub.id.vn";
        _options.FromDisplayName = "TutorHub";
        var mechanisms = new HashSet<string> { "XOAUTH2", "PLAIN", "LOGIN" };
        _smtpClientMock.SetupGet(c => c.AuthenticationMechanisms).Returns(mechanisms);
        MimeMessage? message = null;
        _smtpClientMock.Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()))
            .Callback<MimeMessage, CancellationToken, ITransferProgress>((value, _, _) => message = value)
            .ReturnsAsync("250 Accepted");
        var sender = new MailKitEmailSender(Microsoft.Extensions.Options.Options.Create(_options), NullLogger<MailKitEmailSender>.Instance, () => _smtpClientMock.Object);
        using var cancellation = new CancellationTokenSource();

        await sender.SendEmailAsync("student@example.com", "Notification", "<p>Course update</p>", "email:delivery-123", cancellation.Token);

        _smtpClientMock.Verify(c => c.ConnectAsync("smtp.resend.com", port, transport, cancellation.Token), Times.Once);
        _smtpClientMock.Verify(c => c.AuthenticateAsync("resend", "re_test_key_with_underscores", cancellation.Token), Times.Once);
        _smtpClientMock.Verify(c => c.SendAsync(It.IsAny<MimeMessage>(), cancellation.Token, It.IsAny<ITransferProgress>()), Times.Once);
        _smtpClientMock.Verify(c => c.DisconnectAsync(true, CancellationToken.None), Times.Once);
        mechanisms.Should().NotContain("XOAUTH2");
        mechanisms.Should().Contain("PLAIN");
        message!.From.Mailboxes.Single().Name.Should().Be("TutorHub");
        message.From.Mailboxes.Single().Address.Should().Be("no-reply@tutorhub.id.vn");
        message.MessageId.Should().Be("delivery-123@tutorhub.id.vn");
        message.HtmlBody.Should().Be("<p>Course update</p>");
        message.TextBody.Should().Be("Course update");
        message.Headers["X-Correlation-ID"].Should().Be("email:delivery-123");
        message.Headers["Resend-Idempotency-Key"].Should().Be("email:delivery-123");
    }

    [Fact]
    public async Task HtmlTemplate_IncludesReadablePlainTextAlternative()
    {
        MimeMessage? message = null;
        _smtpClientMock.Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()))
            .Callback<MimeMessage, CancellationToken, ITransferProgress>((value, _, _) => message = value).ReturnsAsync("250 OK");
        var template = EmailTemplates.Welcome("Minh Anh", "owner@example.com", UserRole.Student, DateTime.UtcNow, "https://test.tutorhub.local");
        var sender = new MailKitEmailSender(Microsoft.Extensions.Options.Options.Create(_options), NullLogger<MailKitEmailSender>.Instance, () => _smtpClientMock.Object);

        await sender.SendEmailAsync("owner@example.com", template.Subject, template.Html);

        message!.HtmlBody.Should().Contain("<html lang=\"vi\">");
        message.TextBody.Should().Contain("Email đăng ký: owner@example.com");
        message.TextBody.Should().Contain("https://test.tutorhub.local/auth/login");
        message.TextBody.Should().NotContain("<table").And.NotContain("[if mso]").And.NotContain("font-family");
    }

    [Fact]
    public async Task SendEmailAsync_NonResendHost_DoesNotAddResendIdempotencyKey()
    {
        MimeMessage? capturedMessage = null;
        _smtpClientMock
            .Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()))
            .Callback<MimeMessage, CancellationToken, ITransferProgress>((m, _, _) => capturedMessage = m)
            .ReturnsAsync("250 OK");

        var sender = new MailKitEmailSender(
            Microsoft.Extensions.Options.Options.Create(_options),
            NullLogger<MailKitEmailSender>.Instance,
            () => _smtpClientMock.Object);

        await sender.SendEmailAsync("student@test.com", "Subject", "<p>Body</p>", "email:abc");

        capturedMessage!.Headers.Contains("Resend-Idempotency-Key").Should().BeFalse();
    }

    [Fact]
    public async Task SendEmailAsync_WhenDisconnectThrowsAfterSend_DoesNotThrow()
    {
        _smtpClientMock
            .Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), It.IsAny<ITransferProgress>()))
            .ReturnsAsync("250 OK");
        _smtpClientMock
            .Setup(c => c.DisconnectAsync(true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Connection reset on quit"));

        var sender = new MailKitEmailSender(
            Microsoft.Extensions.Options.Options.Create(_options),
            NullLogger<MailKitEmailSender>.Instance,
            () => _smtpClientMock.Object);

        var act = () => sender.SendEmailAsync("student@test.com", "Subject", "Body", "email:xyz");
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task LogOnlyEmailSender_DoesNotLogEmailBodyOrOtp()
    {
        var loggedMessages = new List<string>();
        var loggerMock = new Mock<ILogger<LogOnlyEmailSender>>();
        loggerMock
            .Setup(l => l.Log(
                It.IsAny<LogLevel>(),
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(inv =>
            {
                var state = inv.Arguments[2];
                var formatter = (Delegate)inv.Arguments[4];
                var text = (string)formatter.DynamicInvoke(state, inv.Arguments[3])!;
                loggedMessages.Add(text);
            }));

        var sender = new LogOnlyEmailSender(loggerMock.Object);
        await sender.SendEmailAsync("student@test.com", "Mã xác thực", "<p>Mã OTP của bạn là 948271</p>", "corr-otp");

        loggedMessages.Should().ContainSingle();
        loggedMessages[0].Should().NotContain("student@test.com");
        loggedMessages[0].Should().NotContain("Mã xác thực");
        loggedMessages[0].Should().Contain("corr-otp");
        loggedMessages[0].Should().NotContain("948271");
    }
}
