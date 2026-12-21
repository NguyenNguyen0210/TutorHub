using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.BackgroundJobs;

public sealed class SessionReminderJob(
    IServiceScopeFactory scopes, IClock clock, ILogger<SessionReminderJob> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private const int MaxConcurrency = 4;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await ProcessDueAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not scan session reminders");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task ProcessDueAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cutoff = clock.UtcNow;
        var due = db.Reminders.AsNoTracking()
            .Where(r => r.Status == ReminderStatus.Pending && r.DueAt <= cutoff);
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = cancellationToken };
        var page = due;
        while (true)
        {
            var batch = await page.OrderBy(r => r.DueAt).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.SessionId, r.DueAt })
                .Take(BatchSize).ToListAsync(cancellationToken);

            await Parallel.ForEachAsync(batch, options, async (item, token) =>
            {
                try
                {
                    await ProcessReminderAsync(item.Id, item.SessionId, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogError(ex, "Could not process reminder {ReminderId} for session {SessionId}",
                        item.Id, item.SessionId);
                }
            });

            if (batch.Count < BatchSize) return;
            // Failed rows stay pending for the next tick. Never spin on them in this pass.
            var last = batch[^1];
            page = due.Where(r => r.DueAt > last.DueAt ||
                (r.DueAt == last.DueAt && r.Id.CompareTo(last.Id) > 0));
        }
    }

    private async Task ProcessReminderAsync(Guid id, Guid sessionId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var locks = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();

        await using var tx = await locks.BeginTransactionAsync(db, cancellationToken)
            ?? throw new InvalidOperationException("Reminder processing requires a transaction.");
        // Session first, matching schedule, cancellation, dispute and payout writers.
        await locks.LockRowAsync(db, $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {sessionId} FOR UPDATE", cancellationToken);
        await locks.LockRowAsync(db, $"SELECT 1 FROM \"Reminders\" WHERE \"Id\" = {id} FOR UPDATE", cancellationToken);
        var item = await db.Reminders
            .Where(r => r.Id == id && r.SessionId == sessionId && r.Status == ReminderStatus.Pending)
            .Select(r => new
            {
                Reminder = r, r.Session,
                StudentId = r.Session.Enrollment.StudentProfile.UserId,
                TutorId = r.Session.Enrollment.TutorProfile.UserId
            })
            .SingleOrDefaultAsync(cancellationToken);
        var now = clock.UtcNow;
        if (item == null || item.Reminder.DueAt > now) return;

        var reminder = item.Reminder;
        var session = item.Session;
        IReadOnlyList<NotificationMessage> messages = [];
        if (!reminder.IsCurrent(session))
        {
            reminder.Cancel();
        }
        else if (reminder.Deadline <= now)
        {
            reminder.Expire();
        }
        else
        {
            messages = reminder.Type == ReminderType.SessionStartingSoon
                ? await notifications.CreateAsync(new SessionReminderDueNotice(
                    sessionId, session.EnrollmentId, item.StudentId, item.TutorId, reminder.Deadline), cancellationToken)
                : await notifications.CreateAsync(new GracePeriodClosingSoonNotice(
                    sessionId, session.EnrollmentId, item.StudentId, item.TutorId, session.SessionNumber,
                    reminder.Deadline), cancellationToken);
            if (messages.Count > 0)
                reminder.MarkProcessed(now);
            else
                reminder.Cancel();
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        await notifications.SendAsync(messages, cancellationToken);
    }
}
