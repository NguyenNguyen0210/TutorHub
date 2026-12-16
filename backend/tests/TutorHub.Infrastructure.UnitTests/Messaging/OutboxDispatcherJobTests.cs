using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Events;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Messaging.Outbox;
using TutorHub.Infrastructure.Time;
using TutorHub.Infrastructure.UnitTests.TestHelpers;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.Messaging;

public class OutboxDispatcherJobTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<IPublisher> _publisherMock = new();
    private readonly Mock<ILogger<OutboxDispatcherJob>> _loggerMock = new();
    private readonly Mock<IServiceScopeFactory> _scopeFactoryMock = new();
    private readonly Mock<IServiceScope> _scopeMock = new();
    private readonly Mock<IServiceProvider> _serviceProviderMock = new();

    public OutboxDispatcherJobTests()
    {
        _scopeFactoryMock.Setup(s => s.CreateScope()).Returns(_scopeMock.Object);
        _scopeMock.Setup(s => s.ServiceProvider).Returns(_serviceProviderMock.Object);
        _serviceProviderMock.Setup(sp => sp.GetService(typeof(IAppDbContext))).Returns(_dbContextMock.Object);
        _serviceProviderMock.Setup(sp => sp.GetService(typeof(IPublisher))).Returns(_publisherMock.Object);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenPendingMessageExists_DispatchesAndMarksProcessed()
    {
        // Arrange
        var eventId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var tutorUserId = Guid.NewGuid();
        var domainEvent = new TutorApplicationSubmittedEvent(appId, tutorUserId, eventId);

        var payload = JsonSerializer.Serialize(domainEvent, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var outboxMessage = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            EventVersion = 1,
            AggregateType = "TutorApplication",
            AggregateId = appId,
            Payload = payload,
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Status = OutboxMessageStatus.Pending
        };

        var outboxList = new List<OutboxMessage> { outboxMessage };
        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outboxList).Object);

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        outboxMessage.Status.Should().Be(OutboxMessageStatus.Processed);
        outboxMessage.ProcessedAt.Should().NotBeNull();
        outboxMessage.LockedBy.Should().BeNull();

        _publisherMock.Verify(
            p => p.Publish(It.Is<object>(obj => obj is TutorApplicationSubmittedEvent && ((TutorApplicationSubmittedEvent)obj).ApplicationId == appId && ((TutorApplicationSubmittedEvent)obj).TutorUserId == tutorUserId), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenPublishFails_IncrementsRetryCountAndSetsNextAttemptAt()
    {
        // Arrange
        var eventId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var domainEvent = new TutorApplicationSubmittedEvent(appId, Guid.NewGuid(), eventId);
        var payload = JsonSerializer.Serialize(domainEvent, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var outboxMessage = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            EventVersion = 1,
            AggregateType = "TutorApplication",
            AggregateId = appId,
            Payload = payload,
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0
        };

        var outboxList = new List<OutboxMessage> { outboxMessage };
        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outboxList).Object);

        _publisherMock
            .Setup(p => p.Publish(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Simulated transient transport failure"));

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        outboxMessage.Status.Should().Be(OutboxMessageStatus.Pending);
        outboxMessage.RetryCount.Should().Be(1);
        outboxMessage.NextAttemptAt.Should().NotBeNull();
        outboxMessage.NextAttemptAt!.Value.Should().BeAfter(DateTime.UtcNow.AddSeconds(3));
        outboxMessage.LastError.Should().Contain("Simulated transient transport failure");
        outboxMessage.LockedBy.Should().BeNull();
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenReachesMaxRetries_TransitionsToDeadLettered()
    {
        // Arrange
        var eventId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var domainEvent = new TutorApplicationSubmittedEvent(appId, Guid.NewGuid(), eventId);
        var payload = JsonSerializer.Serialize(domainEvent, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var outboxMessage = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            EventVersion = 1,
            AggregateType = "TutorApplication",
            AggregateId = appId,
            Payload = payload,
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Status = OutboxMessageStatus.Pending,
            RetryCount = 4
        };

        var outboxList = new List<OutboxMessage> { outboxMessage };
        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outboxList).Object);

        _publisherMock
            .Setup(p => p.Publish(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Fatal error"));

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(1);
        outboxMessage.Status.Should().Be(OutboxMessageStatus.DeadLettered);
        outboxMessage.DeadLetteredAt.Should().NotBeNull();
        outboxMessage.RetryCount.Should().Be(5);
        outboxMessage.LockedBy.Should().BeNull();
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenNextAttemptAtIsInFuture_SkipsMessage()
    {
        // Arrange
        var outboxMessage = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            Payload = "{}",
            Status = OutboxMessageStatus.Pending,
            NextAttemptAt = DateTime.UtcNow.AddMinutes(5)
        };

        var outboxList = new List<OutboxMessage> { outboxMessage };
        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outboxList).Object);

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());

        // Act
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        // Assert
        processedCount.Should().Be(0);
        outboxMessage.Status.Should().Be(OutboxMessageStatus.Pending);
        _publisherMock.Verify(p => p.Publish(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_ResolvesPublisherFromSeparateScopeThanOutboxContext()
    {
        var domainEvent = new TutorApplicationSubmittedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var payload = JsonSerializer.Serialize(domainEvent, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = domainEvent.EventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            AggregateType = "TutorApplication",
            AggregateId = domainEvent.ApplicationId,
            Payload = payload,
            Status = OutboxMessageStatus.Pending
        };

        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(new List<OutboxMessage> { message }).Object);

        var scopeIds = new List<Guid>();
        Guid? dbScopeId = null;
        Guid? publisherScopeId = null;

        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(f => f.CreateScope()).Returns(() =>
        {
            var id = Guid.NewGuid();
            scopeIds.Add(id);

            var sp = new Mock<IServiceProvider>();
            sp.Setup(p => p.GetService(typeof(IAppDbContext))).Returns(() =>
            {
                dbScopeId = id;
                return _dbContextMock.Object;
            });
            sp.Setup(p => p.GetService(typeof(IPublisher))).Returns(() =>
            {
                publisherScopeId = id;
                return _publisherMock.Object;
            });

            var scope = new Mock<IServiceScope>();
            scope.SetupGet(s => s.ServiceProvider).Returns(sp.Object);
            return scope.Object;
        });

        var job = new OutboxDispatcherJob(factory.Object, _loggerMock.Object, new SystemClock());
        await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        publisherScopeId.Should().NotBeNull();
        dbScopeId.Should().NotBeNull();
        publisherScopeId!.Value.Should().NotBe(dbScopeId!.Value);
        message.Status.Should().Be(OutboxMessageStatus.Processed);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenPayloadIsMalformedJson_DeadLettersImmediately()
    {
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            Payload = "{ invalid-json",
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0
        };

        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(new List<OutboxMessage> { message }).Object);

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processedCount.Should().Be(1);
        message.Status.Should().Be(OutboxMessageStatus.DeadLettered);
        message.DeadLetteredAt.Should().NotBeNull();
        message.RetryCount.Should().Be(1);
        message.NextAttemptAt.Should().BeNull();
        _publisherMock.Verify(p => p.Publish(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenStoppingTokenCancelledDuringPublish_PropagatesWithoutIncrementingRetry()
    {
        using var cts = new CancellationTokenSource();
        var domainEvent = new TutorApplicationSubmittedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var payload = JsonSerializer.Serialize(domainEvent, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = domainEvent.EventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            Payload = payload,
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0
        };

        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(new List<OutboxMessage> { message }).Object);
        _publisherMock.Setup(p => p.Publish(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());
        var act = () => job.ProcessPendingMessagesBatchAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        message.RetryCount.Should().Be(0);
        message.Status.Should().Be(OutboxMessageStatus.Processing);
    }

    [Fact]
    public async Task ProcessPendingMessagesBatchAsync_WhenFinalizeThrowsDbUpdateConcurrencyException_ContinuesProcessingBatch()
    {
        var event1 = new TutorApplicationSubmittedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var event2 = new TutorApplicationSubmittedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var msg1 = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = event1.EventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            Payload = JsonSerializer.Serialize(event1, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            Status = OutboxMessageStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddSeconds(-2)
        };
        var msg2 = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = event2.EventId,
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            Payload = JsonSerializer.Serialize(event2, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            Status = OutboxMessageStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddSeconds(-1)
        };

        var outboxList = new List<OutboxMessage> { msg1, msg2 };
        _dbContextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outboxList).Object);

        var saveCall = 0;
        _dbContextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                saveCall++;
                // Call 1: claim msg1; Call 2: finalize msg1 (simulate lost lease xmin conflict);
                // Call 3: claim msg2; Call 4: finalize msg2.
                if (saveCall == 2)
                {
                    throw new DbUpdateConcurrencyException("Simulated lost lease.");
                }

                return 1;
            });

        var job = new OutboxDispatcherJob(_scopeFactoryMock.Object, _loggerMock.Object, new SystemClock());
        var processedCount = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processedCount.Should().Be(2);
        msg2.Status.Should().Be(OutboxMessageStatus.Processed);
    }
}
