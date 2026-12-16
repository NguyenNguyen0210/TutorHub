using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Messaging.Outbox;

namespace TutorHub.Api.IntegrationTests;

public class OutboxDispatcherIntegrationTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private Task ClearDueOutboxMessagesAsync()
        => Db.OutboxMessages
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Processing)
            .ExecuteDeleteAsync();

    private static string SerializeEvent(IBusinessEvent domainEvent)
        => JsonSerializer.Serialize(domainEvent, domainEvent.GetType(), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

    [Fact]
    public async Task HandlerSaveChangesFailure_DoesNotPolluteOutboxDbContext_AndPersistsRetryCount()
    {
        await ClearDueOutboxMessagesAsync();
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var evt = new TutorApplicationSubmittedEvent(Guid.NewGuid(), tutorUser.Id, Guid.NewGuid());
        var msg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            EventType = evt.EventType,
            AggregateType = evt.AggregateType,
            AggregateId = evt.AggregateId,
            Payload = SerializeEvent(evt),
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddSeconds(-5),
            Status = OutboxMessageStatus.Pending
        };
        Db.OutboxMessages.Add(msg);
        await Db.SaveChangesAsync();

        var realFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var failingFactory = new CustomPublisherScopeFactory(realFactory, async (sp, ct) =>
        {
            // Mutate the handler's own DbContext with an invalid entity and fail SaveChangesAsync,
            // leaving the handler's ChangeTracker dirty.
            var handlerDb = sp.GetRequiredService<IAppDbContext>();
            handlerDb.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                UserId = Guid.NewGuid(), // Non-existent FK user triggers DbUpdateException
                Title = "Dirty",
                Message = "Dirty",
                Type = "Test",
                CreatedAt = DateTime.UtcNow
            });
            await handlerDb.SaveChangesAsync(ct);
        });

        var job = new OutboxDispatcherJob(
            failingFactory,
            NullLogger<OutboxDispatcherJob>.Instance,
            Scope.ServiceProvider.GetRequiredService<IClock>());

        var processed = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processed.Should().Be(1);
        var persisted = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        persisted.Status.Should().Be(OutboxMessageStatus.Pending);
        persisted.RetryCount.Should().Be(1);
        persisted.NextAttemptAt.Should().NotBeNull();
        persisted.LastError.Should().NotBeNullOrWhiteSpace();
        persisted.LockedBy.Should().BeNull();
    }

    [Fact]
    public async Task StaleLease_WhenXminChangesBeforeFinalize_DoesNotOverwriteNewerWorkerState()
    {
        await ClearDueOutboxMessagesAsync();
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var evt = new TutorApplicationSubmittedEvent(Guid.NewGuid(), tutorUser.Id, Guid.NewGuid());
        var msg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            EventType = evt.EventType,
            AggregateType = evt.AggregateType,
            AggregateId = evt.AggregateId,
            Payload = SerializeEvent(evt),
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddSeconds(-5),
            Status = OutboxMessageStatus.Pending
        };
        Db.OutboxMessages.Add(msg);
        await Db.SaveChangesAsync();

        var realFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var staleLeaseFactory = new CustomPublisherScopeFactory(realFactory, async (_, ct) =>
        {
            // Simulate Worker B reclaiming the expired lease and marking it Processed (advancing PostgreSQL xmin).
            using var otherScope = realFactory.CreateScope();
            var otherDb = otherScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var row = await otherDb.OutboxMessages.SingleAsync(m => m.Id == msg.Id, ct);
            row.Status = OutboxMessageStatus.Processed;
            row.LockedBy = "worker-b";
            row.LockedUntil = null;
            row.ProcessedAt = DateTime.UtcNow;
            await otherDb.SaveChangesAsync(ct);
        });

        var job = new OutboxDispatcherJob(
            staleLeaseFactory,
            NullLogger<OutboxDispatcherJob>.Instance,
            Scope.ServiceProvider.GetRequiredService<IClock>());

        var processed = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processed.Should().Be(1);
        var persisted = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        persisted.Status.Should().Be(OutboxMessageStatus.Processed);
        persisted.LockedBy.Should().Be("worker-b");
    }

    [Fact]
    public async Task BatchIsolation_WhenFirstMessageDeadLetters_SecondMessageStillProcesses()
    {
        await ClearDueOutboxMessagesAsync();
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var validEvt = new TutorApplicationSubmittedEvent(Guid.NewGuid(), tutorUser.Id, Guid.NewGuid());

        var badMsg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            EventType = BusinessEventTypes.TutorApplicationSubmitted,
            AggregateType = "TutorApplication",
            AggregateId = Guid.NewGuid(),
            Payload = "{ broken-json",
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddSeconds(-10),
            Status = OutboxMessageStatus.Pending
        };
        var goodMsg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = validEvt.EventId,
            EventType = validEvt.EventType,
            AggregateType = validEvt.AggregateType,
            AggregateId = validEvt.AggregateId,
            Payload = SerializeEvent(validEvt),
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddSeconds(-5),
            Status = OutboxMessageStatus.Pending
        };

        Db.OutboxMessages.AddRange(badMsg, goodMsg);
        await Db.SaveChangesAsync();

        var job = new OutboxDispatcherJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<OutboxDispatcherJob>.Instance,
            Scope.ServiceProvider.GetRequiredService<IClock>());

        var processed = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processed.Should().Be(2);
        var badAfter = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == badMsg.Id);
        badAfter.Status.Should().Be(OutboxMessageStatus.DeadLettered);

        var goodAfter = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == goodMsg.Id);
        goodAfter.Status.Should().Be(OutboxMessageStatus.Processed);
    }

    [Fact]
    public async Task CancelledOutboxMessage_IsExcludedFromDispatchAndNotMarkedDeadLettered()
    {
        await ClearDueOutboxMessagesAsync();
        var sessionId = Guid.NewGuid();
        var reminder = new SessionReminderDueEvent(sessionId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddHours(1));
        var msg = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = reminder.EventId,
            EventType = reminder.EventType,
            AggregateType = reminder.AggregateType,
            AggregateId = sessionId,
            Payload = SerializeEvent(reminder),
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddSeconds(-5),
            Status = OutboxMessageStatus.Pending
        };
        Db.OutboxMessages.Add(msg);
        await Db.SaveChangesAsync();

        await Db.CancelPendingOutboxMessagesAsync(sessionId, BusinessEventTypes.SessionReminderDue, CancellationToken.None);

        var afterCancel = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        afterCancel.Status.Should().Be(OutboxMessageStatus.Cancelled);

        var job = new OutboxDispatcherJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<OutboxDispatcherJob>.Instance,
            Scope.ServiceProvider.GetRequiredService<IClock>());

        var processed = await job.ProcessPendingMessagesBatchAsync(CancellationToken.None);

        processed.Should().Be(0);
        var afterDispatch = await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        afterDispatch.Status.Should().Be(OutboxMessageStatus.Cancelled);
    }

    private sealed class CustomPublisherScopeFactory(
        IServiceScopeFactory inner,
        Func<IServiceProvider, CancellationToken, Task> onPublishAsync) : IServiceScopeFactory
    {
        public IServiceScope CreateScope()
            => new CustomScope(inner.CreateScope(), onPublishAsync);

        private sealed class CustomScope(
            IServiceScope innerScope,
            Func<IServiceProvider, CancellationToken, Task> onPublishAsync) : IServiceScope
        {
            public IServiceProvider ServiceProvider { get; } = new CustomProvider(innerScope.ServiceProvider, onPublishAsync);
            public void Dispose() => innerScope.Dispose();
        }

        private sealed class CustomProvider(
            IServiceProvider innerProvider,
            Func<IServiceProvider, CancellationToken, Task> onPublishAsync) : IServiceProvider
        {
            public object? GetService(Type serviceType)
                => serviceType == typeof(IPublisher)
                    ? new DelegatePublisher(innerProvider, onPublishAsync)
                    : innerProvider.GetService(serviceType);
        }

        private sealed class DelegatePublisher(
            IServiceProvider sp,
            Func<IServiceProvider, CancellationToken, Task> onPublishAsync) : IPublisher
        {
            public Task Publish(object notification, CancellationToken cancellationToken = default)
                => onPublishAsync(sp, cancellationToken);

            public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
                where TNotification : INotification
                => onPublishAsync(sp, cancellationToken);
        }
    }
}
