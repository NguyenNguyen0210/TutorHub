using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.LearningRecords.CreateLearningRecord;
using TutorHub.Application.Features.Notifications.EventHandlers;
using TutorHub.Application.Features.Sessions.ScheduleSession;
using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.Tutors.GetTutorBusySlots;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Lesson 6.1 PostgreSQL concurrency & regression integration tests:
/// - Adjacent half-open intervals [Start, End) do not overlap
/// - Concurrent schedules for same Tutor on different sessions
/// - Concurrent schedules by 2 different Tutors for same Student
/// - Concurrent single schedule vs batch schedule
/// - Batch all-or-nothing rollback on single invalid item
/// - Minimum notice validated AFTER acquiring locks (catches expiry during lock wait)
/// - Duplicate LearningRecord returns 409 Conflict via unique index
/// - Suspended/Banned Tutor hidden from public busy slots
/// - Reschedule & TutorCannotContinue cancel pending reminders + stale reminder guard
/// </summary>
public class SessionSchedulingConcurrencyTests : IntegrationTestBase
{
    public SessionSchedulingConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private async Task<(User TutorUser, TutorProfile Tutor, User StudentUser, Enrollment Enrollment, List<Session> Sessions)>
        SeedActiveEnrollmentAsync(User? existingStudentUser = null, StudentProfile? existingStudentProfile = null)
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (seededStudentUser, seededStudentProfile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var studentUser = existingStudentUser ?? seededStudentUser;
        var studentProfile = existingStudentProfile ?? seededStudentProfile;

        var now = DateTime.UtcNow;
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            CreatedAt = now
        };
        booking.MarkPaid(now);
        Db.Bookings.Add(booking);
        await Db.SaveChangesAsync();

        var loadedBooking = await Db.Bookings
            .Include(b => b.StudentProfile).ThenInclude(s => s.User)
            .Include(b => b.TutorProfile).ThenInclude(t => t.User)
            .SingleAsync(b => b.Id == booking.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(loadedBooking, now, CancellationToken.None);
        await Db.SaveChangesAsync();

        var sessions = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        return (tutorUser, tutor, studentUser, enrollment, sessions);
    }

    private HttpClient CreateAuthenticatedClient(User user)
    {
        var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(user));
        return client;
    }

    [Fact]
    public async Task AdjacentSessions_SameTutorAndStudent_DoNotOverlap()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        var start1 = DateTime.UtcNow.AddDays(3);
        var end1 = start1.AddMinutes(60);
        var start2 = end1; // Exactly adjacent: [start1, end1) and [end1, end2)
        var end2 = start2.AddMinutes(60);

        var first = await SendAsync(new ScheduleSessionCommand(sessions[0].Id, start1, end1));
        var second = await SendAsync(new ScheduleSessionCommand(sessions[1].Id, start2, end2));

        first.Status.Should().Be(SessionStatus.Scheduled);
        second.Status.Should().Be(SessionStatus.Scheduled);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentSingleSchedules_SameTutorDifferentSessions_OverlappingTime_OnlyOneSucceeds()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        using var client1 = CreateAuthenticatedClient(tutorUser);
        using var client2 = CreateAuthenticatedClient(tutorUser);

        var start = DateTime.UtcNow.AddDays(4);
        var payload = new { startAt = start, endAt = start.AddMinutes(60) };

        var responses = await Task.WhenAll(
            client1.PostAsJsonAsync($"/api/v1/sessions/{sessions[0].Id}/schedule", payload),
            client2.PostAsJsonAsync($"/api/v1/sessions/{sessions[1].Id}/schedule", payload));

        responses.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);

        var scheduledCount = await Db.Sessions.AsNoTracking()
            .CountAsync(s => (s.Id == sessions[0].Id || s.Id == sessions[1].Id) && s.Status == SessionStatus.Scheduled);
        scheduledCount.Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentSchedules_TwoTutorsSameStudent_OverlappingTime_OnlyOneSucceeds()
    {
        var (tutorAUser, _, studentUser, enrollmentA, sessionsA) = await SeedActiveEnrollmentAsync();
        var studentProfile = await Db.StudentProfiles.SingleAsync(s => s.Id == enrollmentA.StudentProfileId);
        var (tutorBUser, _, _, _, sessionsB) = await SeedActiveEnrollmentAsync(studentUser, studentProfile);

        var start = DateTime.UtcNow.AddDays(5);
        var end = start.AddMinutes(60);

        async Task<bool> TryScheduleInOwnScopeAsync(Guid actingTutorUserId, Guid sessionId)
        {
            using var scope = Factory.Services.CreateScope();
            var currentUser = new TestCurrentUserService();
            currentUser.Set(actingTutorUserId, UserRole.Tutor);
            var handler = new ScheduleSessionCommandHandler(
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                currentUser,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                scope.ServiceProvider.GetRequiredService<ISessionSchedulePolicy>(),
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(new ScheduleSessionCommand(sessionId, start, end), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            TryScheduleInOwnScopeAsync(tutorAUser.Id, sessionsA[0].Id),
            TryScheduleInOwnScopeAsync(tutorBUser.Id, sessionsB[0].Id));

        outcomes.Should().BeEquivalentTo([true, false]);

        var scheduledCount = await Db.Sessions.AsNoTracking()
            .CountAsync(s => (s.Id == sessionsA[0].Id || s.Id == sessionsB[0].Id) && s.Status == SessionStatus.Scheduled);
        scheduledCount.Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentSingleAndBatchSchedule_SameTutor_OverlappingTime_OnlyOneSucceeds()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        using var clientSingle = CreateAuthenticatedClient(tutorUser);
        using var clientBatch = CreateAuthenticatedClient(tutorUser);

        var start = DateTime.UtcNow.AddDays(6);
        var end = start.AddMinutes(60);

        var singleTask = clientSingle.PostAsJsonAsync(
            $"/api/v1/sessions/{sessions[0].Id}/schedule",
            new { startAt = start, endAt = end });

        var batchTask = clientBatch.PostAsJsonAsync(
            "/api/v1/sessions/schedule-batch",
            new
            {
                items = new[]
                {
                    new { sessionId = sessions[1].Id, startAt = start, endAt = end },
                    new { sessionId = sessions[2].Id, startAt = start.AddHours(2), endAt = start.AddHours(3) }
                }
            });

        var responses = await Task.WhenAll(singleTask, batchTask);
        responses.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);

        // Verify no two scheduled sessions overlap for this tutor.
        var scheduled = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == sessions[0].EnrollmentId && s.Status == SessionStatus.Scheduled)
            .OrderBy(s => s.StartAt)
            .ToListAsync();

        for (var i = 1; i < scheduled.Count; i++)
        {
            (scheduled[i - 1].StartAt < scheduled[i].EndAt && scheduled[i].StartAt < scheduled[i - 1].EndAt)
                .Should().BeFalse("concurrent single vs batch scheduling must never produce overlapping sessions");
        }
    }

    [Fact]
    public async Task BatchSchedule_WhenOneItemOverlaps_RollsBackEntireBatchAtomically()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        var existingStart = DateTime.UtcNow.AddDays(7);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, existingStart, existingStart.AddMinutes(60)));

        // Item 1 is valid; Item 2 overlaps sessions[0] -> entire batch must roll back!
        var act = () => SendAsync(new ScheduleSessionsBatchCommand(new List<SessionScheduleItem>
        {
            new(sessions[1].Id, existingStart.AddHours(3), existingStart.AddHours(4)),
            new(sessions[2].Id, existingStart.AddMinutes(30), existingStart.AddMinutes(90))
        }));

        await act.Should().ThrowAsync<ConflictException>();

        var freshS1 = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[1].Id);
        var freshS2 = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[2].Id);
        freshS1.Status.Should().Be(SessionStatus.Unscheduled);
        freshS2.Status.Should().Be(SessionStatus.Unscheduled);
    }

    [Fact]
    public async Task MinimumNotice_ExpiresWhileWaitingForLock_RejectsAfterLockAcquired()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();

        var initialNow = new DateTime(2030, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var mutableClock = new MutableClock(initialNow);
        // Start is 2h01m from initialNow (valid BEFORE waiting for lock),
        // but becomes 1h59m (invalid!) while waiting on AcquireManyAsync.
        var start = initialNow.AddHours(2).AddMinutes(1);
        var end = start.AddMinutes(60);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var realLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var advancingLock = new ClockAdvancingTransactionLock(realLock, () => mutableClock.Advance(TimeSpan.FromMinutes(2)));
        var policy = new SessionSchedulePolicy(
            Microsoft.Extensions.Options.Options.Create(new SchedulingOptions { MinimumNoticeHours = 2 }),
            mutableClock);

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var handler = new ScheduleSessionCommandHandler(db, Factory.CurrentUser, mutableClock, policy, advancingLock);

        var act = () => handler.Handle(new ScheduleSessionCommand(sessions[0].Id, start, end), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("at least 2 hours in advance"));

        (await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[0].Id))
            .Status.Should().Be(SessionStatus.Unscheduled);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task DuplicateLearningRecord_ConcurrentRequests_Returns409Conflict()
    {
        var (tutorUser, _, _, _, sessions) = await SeedActiveEnrollmentAsync();
        var now = DateTime.UtcNow;

        // Transition session[0] to Completed directly so tutor can write its learning record.
        var session = await Db.Sessions.SingleAsync(s => s.Id == sessions[0].Id);
        session.Schedule(now.AddHours(-20), now.AddHours(-19), now.AddDays(-1));
        session.TryStartGracePeriod(now.AddHours(-19), TimeSpan.FromHours(12));
        session.AutoComplete(now);
        await Db.SaveChangesAsync();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        using var client1 = CreateAuthenticatedClient(tutorUser);
        using var client2 = CreateAuthenticatedClient(tutorUser);
        var payload = new { content = "Completed algebra exercises and assigned homework for next class." };

        var responses = await Task.WhenAll(
            client1.PostAsJsonAsync($"/api/v1/sessions/{session.Id}/learning-record", payload),
            client2.PostAsJsonAsync($"/api/v1/sessions/{session.Id}/learning-record", payload));

        responses.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);

        (await Db.LearningRecords.AsNoTracking().CountAsync(r => r.SessionId == session.Id)).Should().Be(1);
    }

    [Theory]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.Banned)]
    public async Task PublicBusySlots_WhenTutorSuspendedOrBanned_ReturnsNotFound(AccountStatus inactiveStatus)
    {
        var (tutorUser, tutor, _, _, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        var start = DateTime.UtcNow.AddDays(2);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, start, start.AddMinutes(60)));

        // Active approved tutor returns busy slot.
        var visible = await SendAsync(new GetTutorBusySlotsQuery(tutor.Id));
        visible.Should().ContainSingle();

        // Suspend or Ban tutor -> public busy slots must throw NotFoundException (404).
        await Db.Users.Where(u => u.Id == tutorUser.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, inactiveStatus));

        var act = () => SendAsync(new GetTutorBusySlotsQuery(tutor.Id));
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task RescheduleAndTutorCannotContinue_CancelPendingReminders_AndStaleReminderIsNeverDelivered()
    {
        var (tutorUser, _, studentUser, enrollment, sessions) = await SeedActiveEnrollmentAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        // 1. Schedule >24h ahead -> creates 1 pending SessionReminderDue outbox row.
        var firstStart = DateTime.UtcNow.AddDays(3);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, firstStart, firstStart.AddMinutes(60)));

        var firstReminder = await Db.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.AggregateId == sessions[0].Id && m.EventType == BusinessEventTypes.SessionReminderDue);
        firstReminder.Status.Should().Be(OutboxMessageStatus.Pending);

        // 2. Reschedule to another slot >24h ahead -> old reminder cancelled, new reminder pending.
        var secondStart = DateTime.UtcNow.AddDays(4);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, secondStart, secondStart.AddMinutes(60)));

        var afterReschedule = await Db.OutboxMessages.AsNoTracking()
            .Where(m => m.AggregateId == sessions[0].Id && m.EventType == BusinessEventTypes.SessionReminderDue)
            .ToListAsync();
        afterReschedule.Single(m => m.Id == firstReminder.Id).Status.Should().Be(OutboxMessageStatus.Cancelled);
        afterReschedule.Count(m => m.Status == OutboxMessageStatus.Pending).Should().Be(1);

        // Even if the stale firstReminder event was already dequeued, handler skips it because StartAt no longer matches!
        var writer = new TutorHub.Application.Features.Notifications.NotificationWriter(
            Db,
            StubIntegrationClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new TutorHub.Application.Options.EmailOptions { SiteUrl = "http://localhost:5173" }),
            NullLogger<TutorHub.Application.Features.Notifications.NotificationWriter>.Instance);
        var notifHandler = new SessionNotificationHandler(
            writer, Db, StubIntegrationClock.Instance, NullLogger<SessionNotificationHandler>.Instance);
        await notifHandler.Handle(new SessionReminderDueEvent(
            sessions[0].Id, enrollment.Id, studentUser.Id, tutorUser.Id, firstStart), CancellationToken.None);
        (await Db.Notifications.AsNoTracking().CountAsync(n => n.Type == BusinessEventTypes.SessionReminderDue)).Should().Be(0);

        // 3. TutorCannotContinue cancels enrollment -> ALL pending reminders for cancelled sessions are cancelled.
        await SendAsync(new TutorCannotContinueCommand(enrollment.Id, "Personal medical leave"));

        var pendingRemindersAfterCancel = await Db.OutboxMessages.AsNoTracking()
            .CountAsync(m => m.AggregateId == sessions[0].Id
                && m.EventType == BusinessEventTypes.SessionReminderDue
                && m.Status == OutboxMessageStatus.Pending);
        pendingRemindersAfterCancel.Should().Be(0);

        // Stale handler check also skips secondStart now that session is Cancelled.
        await notifHandler.Handle(new SessionReminderDueEvent(
            sessions[0].Id, enrollment.Id, studentUser.Id, tutorUser.Id, secondStart), CancellationToken.None);
        (await Db.Notifications.AsNoTracking().CountAsync(n => n.Type == BusinessEventTypes.SessionReminderDue)).Should().Be(0);
    }

    private sealed class MutableClock(DateTime current) : IClock
    {
        public DateTime UtcNow { get; private set; } = current;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }

    private sealed class ClockAdvancingTransactionLock(ITransactionLock inner, Action onAcquireMany) : ITransactionLock
    {
        public bool IsPostgres(IAppDbContext context) => inner.IsPostgres(context);
        public Task<IDbContextTransaction?> BeginTransactionAsync(IAppDbContext context, CancellationToken cancellationToken)
            => inner.BeginTransactionAsync(context, cancellationToken);
        public Task LockRowAsync(IAppDbContext context, FormattableString command, CancellationToken cancellationToken)
            => inner.LockRowAsync(context, command, cancellationToken);
        public Task LockEnrollmentForSessionAsync(IAppDbContext context, Guid sessionId, CancellationToken cancellationToken)
            => inner.LockEnrollmentForSessionAsync(context, sessionId, cancellationToken);
        public Task AcquireAsync(IAppDbContext context, string resource, CancellationToken cancellationToken)
            => inner.AcquireAsync(context, resource, cancellationToken);
        public async Task AcquireManyAsync(IAppDbContext context, IEnumerable<string> resources, CancellationToken cancellationToken)
        {
            await inner.AcquireManyAsync(context, resources, cancellationToken);
            onAcquireMany();
        }
    }
}
