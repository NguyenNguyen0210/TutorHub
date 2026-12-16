using TutorHub.Infrastructure.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Email;

public class EmailDeliveryJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmailDeliveryJob> _logger;
    private readonly string _workerId = Guid.NewGuid().ToString("N");

    public const int LeaseDurationSeconds = 60;
    public const int MaxRetries = 5;

    // Idle polling starts fast so a newly queued email is sent promptly, then backs off
    // exponentially. Without this the loop issued one query every 3 seconds (~29k queries/day)
    // even when the queue was empty, which dominated database egress.
    private static readonly TimeSpan MinIdleDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxIdleDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5)
    ];

    private readonly IClock _clock;

    public EmailDeliveryJob(
        IServiceScopeFactory scopeFactory,
        ILogger<EmailDeliveryJob> logger,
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
        _logger.LogInformation("EmailDeliveryJob started on worker {WorkerId}", _workerId);

        var idleDelay = MinIdleDelay;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                run.Start();
                var processedCount = await ProcessPendingEmailsBatchAsync(stoppingToken);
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

        _logger.LogInformation("EmailDeliveryJob stopped on worker {WorkerId}", _workerId);
    }

    public async Task<int> ProcessPendingEmailsBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var now = _clock.UtcNow;

        var candidateIds = await dbContext.EmailDeliveries
            .AsNoTracking()
            .Where(e => (e.Status == EmailDeliveryStatus.Pending ||
                        (e.Status == EmailDeliveryStatus.Processing && e.LockedUntil != null && e.LockedUntil < now)) &&
                        (e.NextAttemptAt == null || e.NextAttemptAt <= now))
            .OrderBy(e => e.CreatedAt)
            .Select(e => e.Id)
            .Take(20)
            .ToListAsync(cancellationToken);

        if (candidateIds.Count == 0)
        {
            return 0;
        }

        var processedCount = 0;

        foreach (var deliveryId in candidateIds)
        {
            if (cancellationToken.IsCancellationRequested) break;

            try
            {
                await using var deliveryScope = _scopeFactory.CreateAsyncScope();
                var deliveryContext = deliveryScope.ServiceProvider.GetRequiredService<IAppDbContext>();
                var emailSender = deliveryScope.ServiceProvider.GetRequiredService<IEmailSender>();

                // The claim read already materialises the row, so it is reused for sending.
                var delivery = await TryClaimLeaseAsync(deliveryContext, deliveryId, _clock.UtcNow, cancellationToken);
                if (delivery is null) continue;

                await DispatchSingleEmailAsync(deliveryContext, emailSender, delivery, cancellationToken);
                processedCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error processing EmailDelivery {DeliveryId} on worker {WorkerId}", deliveryId, _workerId);
            }
        }

        return processedCount;
    }

    private async Task<EmailDelivery?> TryClaimLeaseAsync(
        IAppDbContext dbContext,
        Guid deliveryId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var leaseUntil = now.AddSeconds(LeaseDurationSeconds);

        var delivery = await dbContext.EmailDeliveries
            .FirstOrDefaultAsync(e => e.Id == deliveryId &&
                (e.Status == EmailDeliveryStatus.Pending || (e.Status == EmailDeliveryStatus.Processing && e.LockedUntil < now)) &&
                (e.NextAttemptAt == null || e.NextAttemptAt <= now), cancellationToken);

        if (delivery == null) return null;

        delivery.Status = EmailDeliveryStatus.Processing;
        delivery.LockedUntil = leaseUntil;
        delivery.LockedBy = _workerId;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return delivery;
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to claim lease for EmailDelivery {DeliveryId}", deliveryId);
            return null;
        }
    }

    private async Task DispatchSingleEmailAsync(
        IAppDbContext dbContext,
        IEmailSender emailSender,
        EmailDelivery delivery,
        CancellationToken cancellationToken)
    {
        Exception? sendError = null;
        try
        {
            using var emailCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            emailCts.CancelAfter(TimeSpan.FromSeconds(30));

            var correlationId = $"email:{delivery.Id}";
            await emailSender.SendEmailAsync(delivery.ToEmail, delivery.Subject, delivery.Body, correlationId, emailCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Graceful shutdown: leave delivery for lease expiry without incrementing RetryCount.
            throw;
        }
        catch (Exception ex)
        {
            sendError = ex;
            _logger.LogError(ex, "Failed sending email delivery {DeliveryId}", delivery.Id);
        }

        if (delivery.LockedBy != _workerId || delivery.Status != EmailDeliveryStatus.Processing)
        {
            return;
        }

        var now = _clock.UtcNow;
        if (sendError is null)
        {
            delivery.Status = EmailDeliveryStatus.Sent;
            delivery.SentAt = now;
            delivery.LockedBy = null;
            delivery.LockedUntil = null;
        }
        else
        {
            delivery.RetryCount++;
            delivery.LastError = sendError.Message.Length > 1000 ? sendError.Message[..1000] : sendError.Message;
            delivery.LockedBy = null;
            delivery.LockedUntil = null;

            if (delivery.RetryCount >= MaxRetries)
            {
                delivery.Status = EmailDeliveryStatus.Failed;
            }
            else
            {
                delivery.Status = EmailDeliveryStatus.Pending;
                var delay = RetryDelays[Math.Min(delivery.RetryCount - 1, RetryDelays.Length - 1)];
                delivery.NextAttemptAt = now.Add(delay);
            }
        }

        await SaveEmailStateAsync(dbContext, delivery, cancellationToken);
    }

    private async Task SaveEmailStateAsync(
        IAppDbContext dbContext,
        EmailDelivery delivery,
        CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _logger.LogWarning(
                "Lost lease (xmin concurrency conflict) while finalizing EmailDelivery {DeliveryId} on worker {WorkerId}; skipping overwrite.",
                delivery.Id, _workerId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception saveEx)
        {
            _logger.LogError(
                saveEx,
                "Failed persisting state for EmailDelivery {DeliveryId} on worker {WorkerId}",
                delivery.Id, _workerId);
        }
    }
}
