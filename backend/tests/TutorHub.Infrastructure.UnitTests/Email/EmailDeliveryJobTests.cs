using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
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
using TutorHub.Infrastructure.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.BackgroundJobs;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Idempotency;
using TutorHub.Infrastructure.Messaging.Outbox;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Time;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.Email;

public class EmailDeliveryJobTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<IEmailSender> _emailSenderMock = new();
    private readonly Mock<ILogger<EmailDeliveryJob>> _loggerMock = new();
    private readonly Mock<IServiceScopeFactory> _scopeFactoryMock = new();
    private readonly Mock<IServiceScope> _scopeMock = new();
    private readonly Mock<IServiceProvider> _serviceProviderMock = new();

    public EmailDeliveryJobTests()
    {
        _scopeFactoryMock.Setup(s => s.CreateScope()).Returns(_scopeMock.Object);
        _scopeMock.Setup(s => s.ServiceProvider).Returns(_serviceProviderMock.Object);
        _serviceProviderMock.Setup(sp => sp.GetService(typeof(IAppDbContext))).Returns(_dbContextMock.Object);
        _serviceProviderMock.Setup(sp => sp.GetService(typeof(IEmailSender))).Returns(_emailSenderMock.Object);
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenPendingEmailExists_SendsEmailAndMarksSent()
    {
        // Arrange
        var deliveryId = Guid.NewGuid();
        var email = new EmailDelivery
        {
            Id = deliveryId,
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "user@test.com",
            Subject = "Test Subject",
            Body = "Test Body",
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        var emailList = new List<EmailDelivery> { email };
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailList).Object);

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingEmailsBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        email.Status.Should().Be(EmailDeliveryStatus.Sent);
        email.SentAt.Should().NotBeNull();
        email.LockedBy.Should().BeNull();

        _emailSenderMock.Verify(
            s => s.SendEmailAsync("user@test.com", "Test Subject", "Test Body", $"email:{deliveryId}", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenSenderThrows_IncrementsRetryAndSetsNextAttemptAt()
    {
        // Arrange
        var deliveryId = Guid.NewGuid();
        var email = new EmailDelivery
        {
            Id = deliveryId,
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "user@test.com",
            Subject = "Test Subject",
            Body = "Test Body",
            Status = EmailDeliveryStatus.Pending,
            RetryCount = 0,
            CreatedAt = DateTime.UtcNow
        };

        var emailList = new List<EmailDelivery> { email };
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailList).Object);

        _emailSenderMock
            .Setup(s => s.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP connection refused"));

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingEmailsBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        email.Status.Should().Be(EmailDeliveryStatus.Pending);
        email.RetryCount.Should().Be(1);
        email.NextAttemptAt.Should().NotBeNull();
        email.NextAttemptAt!.Value.Should().BeAfter(DateTime.UtcNow.AddMilliseconds(-100));
        email.LastError.Should().Contain("SMTP connection refused");
        email.LockedBy.Should().BeNull();
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenMaxRetriesExceeded_TransitionsToFailed()
    {
        // Arrange
        var deliveryId = Guid.NewGuid();
        var email = new EmailDelivery
        {
            Id = deliveryId,
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "user@test.com",
            Subject = "Test Subject",
            Body = "Test Body",
            Status = EmailDeliveryStatus.Pending,
            RetryCount = 4, // 5th attempt will fail
            CreatedAt = DateTime.UtcNow
        };

        var emailList = new List<EmailDelivery> { email };
        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(emailList).Object);

        _emailSenderMock
            .Setup(s => s.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Mailbox not found"));

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingEmailsBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        email.Status.Should().Be(EmailDeliveryStatus.Failed);
        email.RetryCount.Should().Be(5);
        email.LockedBy.Should().BeNull();
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenStoppingTokenCancelled_DoesNotMarkEmailFailed()
    {
        var email = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "user@test.com",
            Subject = "Test Subject",
            Body = "Test Body",
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(new List<EmailDelivery> { email }).Object);
        using var cts = new CancellationTokenSource();
        _emailSenderMock
            .Setup(s => s.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        var act = () => job.ProcessPendingEmailsBatchAsync(cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        email.Status.Should().Be(EmailDeliveryStatus.Processing);
        email.Status.Should().NotBe(EmailDeliveryStatus.Failed);
        email.RetryCount.Should().Be(0);
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenDbUpdateConcurrencyExceptionOnFinalize_HandlesGracefully()
    {
        var email = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "user@test.com",
            Subject = "Test Subject",
            Body = "Test Body",
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(new List<EmailDelivery> { email }).Object);
        var saveCall = 0;
        _dbContextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                saveCall++;
                if (saveCall == 2)
                {
                    throw new DbUpdateConcurrencyException("xmin conflict");
                }
                return Task.FromResult(1);
            });

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        var processedCount = await job.ProcessPendingEmailsBatchAsync(CancellationToken.None);
        processedCount.Should().Be(1);
    }

    [Fact]
    public async Task ProcessPendingEmailsBatchAsync_WhenFirstEmailFails_StillProcessesSecondEmail()
    {
        var first = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "first@test.com",
            Subject = "First",
            Body = "Body 1",
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddSeconds(-2)
        };
        var second = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            ToEmail = "second@test.com",
            Subject = "Second",
            Body = "Body 2",
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddSeconds(-1)
        };

        _dbContextMock.Setup(c => c.EmailDeliveries).Returns(MockDbSetHelper.CreateMockDbSet(new List<EmailDelivery> { first, second }).Object);
        _emailSenderMock
            .Setup(s => s.SendEmailAsync("first@test.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Temporary SMTP error"));

        var job = new EmailDeliveryJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        var processedCount = await job.ProcessPendingEmailsBatchAsync(CancellationToken.None);

        processedCount.Should().Be(2);
        first.Status.Should().Be(EmailDeliveryStatus.Pending);
        first.RetryCount.Should().Be(1);
        second.Status.Should().Be(EmailDeliveryStatus.Sent);
    }
}
