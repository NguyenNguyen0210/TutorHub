using TutorHub.Infrastructure.BackgroundJobs;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Messaging.Outbox;

public class OutboxDispatcherJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxDispatcherJob> _logger;
    private readonly string _workerId = Guid.NewGuid().ToString("N");

    public const int LeaseDurationSeconds = 60;
    public const int HandlerTimeoutSeconds = 45;
    public const int MaxRetries = 5;

    // Idle polling starts fast so newly written outbox rows are picked up quickly, then
    // backs off exponentially. Without this the loop issued one query every 2 seconds
    // (~43k queries/day) even when the outbox was empty, which dominated database egress.
    private static readonly TimeSpan MinIdleDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxIdleDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5)
    ];

    private static readonly Dictionary<string, Type> EventTypeRegistry = new()
    {
        // 1. Marketplace
        [BusinessEventTypes.TutorApplicationSubmitted] = typeof(TutorApplicationSubmittedEvent),
        [BusinessEventTypes.TutorApplicationApproved] = typeof(TutorApplicationApprovedEvent),
        [BusinessEventTypes.TutorApplicationRejected] = typeof(TutorApplicationRejectedEvent),

        // Wallet events are committed by both payments and administrative settlement.
        [BusinessEventTypes.StudentTopUpRequested] = typeof(StudentTopUpRequestedEvent),
        [BusinessEventTypes.StudentTopUpConfirmed] = typeof(StudentTopUpConfirmedEvent),
        [BusinessEventTypes.StudentTopUpRejected] = typeof(StudentTopUpRejectedEvent),
        [BusinessEventTypes.StudentWalletPaymentSucceeded] = typeof(StudentWalletPaymentSucceededEvent),
        [BusinessEventTypes.StudentWithdrawalRequested] = typeof(StudentWithdrawalRequestedEvent),
        [BusinessEventTypes.StudentWithdrawalCompleted] = typeof(StudentWithdrawalCompletedEvent),
        [BusinessEventTypes.StudentWithdrawalFailed] = typeof(StudentWithdrawalFailedEvent),

        // 2. Enrollment
        [BusinessEventTypes.PaymentSucceeded] = typeof(PaymentSucceededEvent),
        [BusinessEventTypes.EnrollmentActivated] = typeof(EnrollmentActivatedEvent),
        [BusinessEventTypes.EnrollmentCancelled] = typeof(EnrollmentCancelledEvent),

        // 3. Sessions & Attendance
        [BusinessEventTypes.SessionScheduled] = typeof(SessionScheduledEvent),
        [BusinessEventTypes.SessionRescheduled] = typeof(SessionRescheduledEvent),
        [BusinessEventTypes.SessionCancelled] = typeof(SessionCancelledEvent),
        [BusinessEventTypes.SessionReminderDue] = typeof(SessionReminderDueEvent),
        [BusinessEventTypes.GracePeriodStarted] = typeof(GracePeriodStartedEvent),
        [BusinessEventTypes.GracePeriodClosingSoon] = typeof(GracePeriodClosingSoonEvent),
        [BusinessEventTypes.SessionIssueReported] = typeof(SessionIssueReportedEvent),
        [BusinessEventTypes.SessionCompleted] = typeof(SessionCompletedEvent),

        // 4. Financial & Payouts
        [BusinessEventTypes.EarningCreated] = typeof(EarningCreatedEvent),
        [BusinessEventTypes.RefundCreated] = typeof(RefundCreatedEvent),
        [BusinessEventTypes.RefundCompleted] = typeof(RefundCompletedEvent),
        [BusinessEventTypes.RefundFailed] = typeof(RefundFailedEvent),
        [BusinessEventTypes.WithdrawalRequested] = typeof(WithdrawalRequestedEvent),
        [BusinessEventTypes.WithdrawalCompleted] = typeof(WithdrawalCompletedEvent),
        [BusinessEventTypes.WithdrawalFailed] = typeof(WithdrawalFailedEvent),

        // 5. Trust, Safety & Disputes
        [BusinessEventTypes.ReviewCreated] = typeof(ReviewCreatedEvent),
        [BusinessEventTypes.DisputeCreated] = typeof(DisputeCreatedEvent),
        [BusinessEventTypes.DisputeResolved] = typeof(DisputeResolvedEvent),
        [BusinessEventTypes.ReportCreated] = typeof(ReportCreatedEvent),
        [BusinessEventTypes.ReportResolved] = typeof(ReportResolvedEvent),
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IClock _clock;

    public OutboxDispatcherJob(
        IServiceScopeFactory scopeFactory,
        ILogger<OutboxDispatcherJob> logger,
        IClock clock)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _clock = clock;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var run = new JobRunLog(_logger, TimeProvider.System);
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["JobName"] = GetType().Name });
        _logger.LogInformation("OutboxDispatcherJob started on worker {WorkerId}", _workerId);

        var idleDelay = MinIdleDelay;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                run.Start();
                var processedCount = await ProcessPendingMessagesBatchAsync(stoppingToken);
                run.Completed(processedCount);

                if (processedCount > 0)
                {
                    // Work was found: reset the backoff and pick up the next batch immediately.
                    idleDelay = MinIdleDelay;
                    continue;
                }

                await Task.Delay(idleDelay, stoppingToken);
                idleDelay = TimeSpan.FromMilliseconds(
                    Math.Min(idleDelay.TotalMilliseconds * 2, MaxIdleDelay.TotalMilliseconds));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                run.Failed(ex, MaxIdleDelay);
                await Task.Delay(MaxIdleDelay, stoppingToken);
            }
        }

        _logger.LogInformation("OutboxDispatcherJob stopped on worker {WorkerId}", _workerId);
    }

    public async Task<int> ProcessPendingMessagesBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var now = _clock.UtcNow;

        // 1. Query pending messages eligible for lease
        var candidateIds = await dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => (m.Status == OutboxMessageStatus.Pending ||
                        (m.Status == OutboxMessageStatus.Processing && m.LockedUntil != null && m.LockedUntil < now)) &&
                        (m.NextAttemptAt == null || m.NextAttemptAt <= now))
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Id)
            .Take(20)
            .ToListAsync(cancellationToken);

        if (candidateIds.Count == 0)
        {
            return 0;
        }

        var processedCount = 0;

        foreach (var messageId in candidateIds)
        {
            if (cancellationToken.IsCancellationRequested) break;

            try
            {
                await using var messageScope = _scopeFactory.CreateAsyncScope();
                var messageContext = messageScope.ServiceProvider.GetRequiredService<IAppDbContext>();

                // The claim read already materialises the row, so it is reused for dispatch.
                var message = await TryClaimLeaseAsync(messageContext, messageId, _clock.UtcNow, cancellationToken);
                if (message is null)
                {
                    continue; // Another worker claimed this message
                }

                await DispatchSingleMessageAsync(messageContext, message, cancellationToken);
                processedCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error processing OutboxMessage {MessageId} on worker {WorkerId}", messageId, _workerId);
            }
        }

        return processedCount;
    }

    private async Task<OutboxMessage?> TryClaimLeaseAsync(
        IAppDbContext dbContext,
        Guid messageId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var leaseUntil = now.AddSeconds(LeaseDurationSeconds);

        var message = await dbContext.OutboxMessages
            .FirstOrDefaultAsync(m => m.Id == messageId &&
                (m.Status == OutboxMessageStatus.Pending || (m.Status == OutboxMessageStatus.Processing && m.LockedUntil < now)) &&
                (m.NextAttemptAt == null || m.NextAttemptAt <= now), cancellationToken);

        if (message == null) return null;

        message.Status = OutboxMessageStatus.Processing;
        message.LockedUntil = leaseUntil;
        message.LockedBy = _workerId;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return message;
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to claim lease for OutboxMessage {MessageId}", messageId);
            return null;
        }
    }

    private async Task DispatchSingleMessageAsync(
        IAppDbContext dbContext,
        OutboxMessage message,
        CancellationToken stoppingToken)
    {
        // Phase A: Deserialize & publish in an isolated DI scope so any failed DbContext writes
        // inside notification handlers never pollute the ChangeTracker of messageContext.
        Exception? dispatchError = null;
        var isPermanentError = false;

        try
        {
            if (!EventTypeRegistry.TryGetValue(message.EventType, out var eventType))
            {
                throw new InvalidOperationException($"Unknown or unregistered event type '{message.EventType}'.");
            }

            var eventObj = JsonSerializer.Deserialize(message.Payload, eventType, JsonOptions)
                ?? throw new JsonException($"Failed to deserialize payload for event type '{message.EventType}'.");

            using var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            handlerCts.CancelAfter(TimeSpan.FromSeconds(HandlerTimeoutSeconds));

            await using var handlerScope = _scopeFactory.CreateAsyncScope();
            var publisher = handlerScope.ServiceProvider.GetRequiredService<IPublisher>();
            await publisher.Publish(eventObj, handlerCts.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown: leave message for lease expiry / next worker without incrementing RetryCount.
            throw;
        }
        catch (JsonException ex)
        {
            dispatchError = ex;
            isPermanentError = true;
            _logger.LogError(ex, "Permanent JSON deserialization failure for OutboxMessage {EventId} ({EventType})", message.EventId, message.EventType);
        }
        catch (Exception ex)
        {
            dispatchError = ex;
            _logger.LogError(ex, "Failed dispatching OutboxMessage {EventId} of type {EventType}", message.EventId, message.EventType);
        }

        // Phase B: Finalize OutboxMessage state on clean dbContext protected by PostgreSQL xmin.
        if (message.LockedBy != _workerId || message.Status != OutboxMessageStatus.Processing)
        {
            return;
        }

        if (dispatchError is null)
        {
            message.Status = OutboxMessageStatus.Processed;
            message.ProcessedAt = _clock.UtcNow;
            message.LockedBy = null;
            message.LockedUntil = null;
        }
        else
        {
            var failNow = _clock.UtcNow;
            message.RetryCount++;
            message.LastError = dispatchError.Message.Length > 1000 ? dispatchError.Message[..1000] : dispatchError.Message;
            message.LockedBy = null;
            message.LockedUntil = null;

            if (isPermanentError || message.RetryCount >= MaxRetries)
            {
                message.Status = OutboxMessageStatus.DeadLettered;
                message.DeadLetteredAt = failNow;
                _logger.LogError(
                    "OutboxMessage {EventId} moved to DeadLettered state (RetryCount={RetryCount}, Permanent={IsPermanent})",
                    message.EventId, message.RetryCount, isPermanentError);
            }
            else
            {
                message.Status = OutboxMessageStatus.Pending;
                var delay = RetryDelays[Math.Min(message.RetryCount - 1, RetryDelays.Length - 1)];
                message.NextAttemptAt = failNow.Add(delay);
            }
        }

        await SaveOutboxStateAsync(dbContext, message, stoppingToken);
    }

    private async Task SaveOutboxStateAsync(
        IAppDbContext dbContext,
        OutboxMessage message,
        CancellationToken stoppingToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(stoppingToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _logger.LogWarning(
                "Lost lease (xmin concurrency conflict) while finalizing OutboxMessage {EventId} on worker {WorkerId}; skipping overwrite.",
                message.EventId, _workerId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception saveEx)
        {
            _logger.LogError(
                saveEx,
                "Failed persisting outbox state for OutboxMessage {EventId} on worker {WorkerId}",
                message.EventId, _workerId);
        }
    }
}
