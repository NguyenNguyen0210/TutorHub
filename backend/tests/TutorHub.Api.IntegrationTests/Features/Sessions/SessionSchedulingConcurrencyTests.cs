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
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.LearningRecords.CreateLearningRecord;
using TutorHub.Application.Features.Sessions.ScheduleSession;
using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.Tutors.GetTutorBusySlots;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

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
        SeedActiveEnrollmentAsync(
            User? existingStudentUser = null,
            StudentProfile? existingStudentProfile = null,
            User? existingTutorUser = null,
            TutorProfile? existingTutorProfile = null,
            int totalSessions = 3)
    {
        User tutorUser;
        TutorProfile tutor;
        User studentUser;
        StudentProfile studentProfile;
        Service service;

        if (existingTutorUser != null && existingTutorProfile != null)
        {
            tutorUser = existingTutorUser;
            tutor = existingTutorProfile;
            service = await Db.Services.FirstAsync(s => s.TutorProfileId == tutor.Id);
            if (existingStudentUser != null && existingStudentProfile != null)
            {
                studentUser = existingStudentUser;
                studentProfile = existingStudentProfile;
            }
            else
            {
                studentUser = new User
                {
                    Id = Guid.NewGuid(),
                    Email = $"sched_student_{Guid.NewGuid():N}@test.local",
                    FullName = "Scheduled Student",
                    PasswordHash = SeedHelper.DemoPasswordHash,
                    Role = UserRole.Student,
                    Status = AccountStatus.Active,
                    CreatedAt = DateTime.UtcNow
                };
                studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id };
                Db.Users.Add(studentUser);
                Db.StudentProfiles.Add(studentProfile);
                await Db.SaveChangesAsync();
            }
        }
        else
        {
            var (seededTutorUser, seededTutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
            tutorUser = seededTutorUser;
            tutor = seededTutor;
            var (seededStudentUser, seededStudentProfile, seededService) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
            studentUser = existingStudentUser ?? seededStudentUser;
            studentProfile = existingStudentProfile ?? seededStudentProfile;
            service = seededService;
        }

        var now = DateTime.UtcNow;
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = totalSessions,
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
        var enrollment = await activation.ActivateAsync(loadedBooking, now);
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
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                currentUser,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                scope.ServiceProvider.GetRequiredService<SessionSchedulePolicy>(),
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

        var connString = Db.Database.GetConnectionString()!;
        Task<bool> t1;
        Task<bool> t2;
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {studentProfile.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            t1 = Task.Run(() => TryScheduleInOwnScopeAsync(tutorAUser.Id, sessionsA[0].Id));
            t2 = Task.Run(() => TryScheduleInOwnScopeAsync(tutorBUser.Id, sessionsB[0].Id));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), t1, t2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var outcomes = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(15));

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
        // but becomes 1h59m (invalid!) while waiting on the profile row lock.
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
        var handler = new ScheduleSessionCommandHandler(new RecordingEmailSender().CreateService(db), db, Factory.CurrentUser, mutableClock, policy, advancingLock);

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

        var firstStart = DateTime.UtcNow.AddDays(3);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, firstStart, firstStart.AddMinutes(60)));

        var first = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[0].Id);
        var reminders = Db.Reminders.AsNoTracking().Where(r => r.SessionId == first.Id);
        var original = await reminders.SingleAsync();
        original.DueAt.Should().Be(first.StartAt!.Value.AddHours(-24));
        original.Status.Should().Be(ReminderStatus.Pending);

        var secondStart = DateTime.UtcNow.AddDays(4);
        await SendAsync(new ScheduleSessionCommand(sessions[0].Id, secondStart, secondStart.AddMinutes(60)));

        var moved = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessions[0].Id);
        (await reminders.SingleAsync(r => r.Id == original.Id)).Status.Should().Be(ReminderStatus.Cancelled);
        var pending = await reminders.SingleAsync(r => r.Status == ReminderStatus.Pending);
        pending.DueAt.Should().Be(moved.StartAt!.Value.AddHours(-24));
        pending.DueAt.Should().NotBe(original.DueAt);

        // 3. TutorCannotContinue cancels enrollment -> ALL pending reminders for cancelled sessions are cancelled.
        await SendAsync(new TutorCannotContinueCommand(enrollment.Id, "Personal medical leave"));

        (await reminders.ToListAsync()).Should().HaveCount(2).And.OnlyContain(r => r.Status == ReminderStatus.Cancelled);
        (await Db.Notifications.AnyAsync(n => n.UserId == studentUser.Id &&
            n.Type == NotificationTypes.SessionReminderDue)).Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_SameTutorDifferentStudents_OverlappingRejectsOne_AndNonOverlappingBothSucceed()
    {
        var (tutorUser, tutor, _, enrollmentA, sessionsA) = await SeedActiveEnrollmentAsync();
        var (_, _, _, _, sessionsB) = await SeedActiveEnrollmentAsync(
            existingTutorUser: tutorUser,
            existingTutorProfile: tutor);
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var overlapStart = DateTime.UtcNow.AddDays(8);
        var overlapEnd = overlapStart.AddMinutes(60);

        async Task<bool> TryScheduleAsync(Guid sessionId, DateTime startAt, DateTime endAt)
        {
            using var scope = Factory.Services.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(tutorUser.Id, UserRole.Tutor);
            var handler = new ScheduleSessionCommandHandler(
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                actor,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                scope.ServiceProvider.GetRequiredService<SessionSchedulePolicy>(),
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(new ScheduleSessionCommand(sessionId, startAt, endAt), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        // Part 1: Overlapping slot for SAME tutor, DIFFERENT students -> barriered on TutorProfiles FOR UPDATE -> only 1 wins.
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"TutorProfiles\" WHERE \"Id\" = {tutor.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var t1 = Task.Run(() => TryScheduleAsync(sessionsA[0].Id, overlapStart, overlapEnd));
            var t2 = Task.Run(() => TryScheduleAsync(sessionsB[0].Id, overlapStart, overlapEnd));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), t1, t2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

            var outcomes = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(15));
            outcomes.Should().BeEquivalentTo([true, false]);
        }

        // Part 2: Adjacent half-open [Start, End) valid slots concurrently -> BOTH succeed!
        var slot1Start = DateTime.UtcNow.AddDays(9);
        var slot1End = slot1Start.AddMinutes(60);
        var slot2Start = slot1End; // adjacent
        var slot2End = slot2Start.AddMinutes(60);

        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"TutorProfiles\" WHERE \"Id\" = {tutor.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var t1 = Task.Run(() => TryScheduleAsync(sessionsA[1].Id, slot1Start, slot1End));
            var t2 = Task.Run(() => TryScheduleAsync(sessionsB[1].Id, slot2Start, slot2End));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), t1, t2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

            var outcomes = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(15));
            outcomes.Should().AllBeEquivalentTo(true);
        }

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyCtx.Sessions.AsNoTracking().CountAsync(s =>
            (s.Id == sessionsA[0].Id || s.Id == sessionsB[0].Id) && s.Status == SessionStatus.Scheduled)).Should().Be(1);
        (await verifyCtx.Sessions.AsNoTracking().CountAsync(s =>
            (s.Id == sessionsA[1].Id || s.Id == sessionsB[1].Id) && s.Status == SessionStatus.Scheduled)).Should().Be(2);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_BatchVsBatch_ReversedSessionAndStudentOrder_ZeroDeadlockAndEnforcesOverlapAtomicity()
    {
        var (tutorUser, tutor, _, enrollmentA, sessionsA) = await SeedActiveEnrollmentAsync(totalSessions: 4);
        var (_, _, _, enrollmentB, sessionsB) = await SeedActiveEnrollmentAsync(
            existingTutorUser: tutorUser,
            existingTutorProfile: tutor,
            totalSessions: 4);
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var firstStudentId = enrollmentA.StudentProfileId.CompareTo(enrollmentB.StudentProfileId) < 0
            ? enrollmentA.StudentProfileId
            : enrollmentB.StudentProfileId;

        async Task<bool> TryBatchAsync(List<SessionScheduleItem> items)
        {
            using var scope = Factory.Services.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(tutorUser.Id, UserRole.Tutor);
            var handler = new ScheduleSessionsBatchHandler(
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                actor,
                scope.ServiceProvider.GetRequiredService<IClock>(),
                scope.ServiceProvider.GetRequiredService<SessionSchedulePolicy>(),
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(new ScheduleSessionsBatchCommand(items), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        // Part 1: Two batches spanning BOTH students in REVERSED item order with valid non-overlapping slots -> BOTH succeed, ZERO deadlock!
        var baseTime = DateTime.UtcNow.AddDays(10);
        var batch1Items = new List<SessionScheduleItem>
        {
            new(sessionsA[0].Id, baseTime, baseTime.AddMinutes(60)),
            new(sessionsB[0].Id, baseTime.AddHours(1), baseTime.AddHours(2))
        };
        var batch2Items = new List<SessionScheduleItem>
        {
            new(sessionsB[1].Id, baseTime.AddHours(2), baseTime.AddHours(3)),
            new(sessionsA[1].Id, baseTime.AddHours(3), baseTime.AddHours(4))
        };

        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {firstStudentId} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var b1 = Task.Run(() => TryBatchAsync(batch1Items));
            var b2 = Task.Run(() => TryBatchAsync(batch2Items));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), b1, b2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

            var outcomes = await Task.WhenAll(b1, b2).WaitAsync(TimeSpan.FromSeconds(15));
            outcomes.Should().AllBeEquivalentTo(true);
        }

        // Part 2: Two batches spanning BOTH students in REVERSED order with an OVERLAPPING slot -> strictly 1 succeeds, loser rolls back completely!
        var conflictStart = DateTime.UtcNow.AddDays(12);
        var overlapBatch1 = new List<SessionScheduleItem>
        {
            new(sessionsA[2].Id, conflictStart, conflictStart.AddMinutes(60)),
            new(sessionsB[2].Id, conflictStart.AddHours(2), conflictStart.AddHours(3))
        };
        var overlapBatch2 = new List<SessionScheduleItem>
        {
            new(sessionsB[3].Id, conflictStart.AddHours(4), conflictStart.AddHours(5)),
            new(sessionsA[3].Id, conflictStart.AddMinutes(30), conflictStart.AddMinutes(90))
        };

        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {firstStudentId} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var b1 = Task.Run(() => TryBatchAsync(overlapBatch1));
            var b2 = Task.Run(() => TryBatchAsync(overlapBatch2));

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), b1, b2);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }

            var outcomes = await Task.WhenAll(b1, b2).WaitAsync(TimeSpan.FromSeconds(15));
            outcomes.Should().BeEquivalentTo([true, false]);
        }

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var validScheduled = await verifyCtx.Sessions.AsNoTracking().CountAsync(s =>
            (s.Id == sessionsA[0].Id || s.Id == sessionsA[1].Id || s.Id == sessionsB[0].Id || s.Id == sessionsB[1].Id)
            && s.Status == SessionStatus.Scheduled);
        validScheduled.Should().Be(4);

        var conflictGroupScheduled = await verifyCtx.Sessions.AsNoTracking().CountAsync(s =>
            (s.Id == sessionsA[2].Id || s.Id == sessionsB[2].Id || s.Id == sessionsA[3].Id || s.Id == sessionsB[3].Id)
            && s.Status == SessionStatus.Scheduled);
        conflictGroupScheduled.Should().Be(2);
    }

    private sealed class MutableClock(DateTime current) : IClock
    {
        public DateTime UtcNow { get; private set; } = current;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }

    private sealed class ClockAdvancingTransactionLock(ITransactionLock inner, Action onProfileLock) : ITransactionLock
    {
        public bool IsPostgres(IAppDbContext context) => inner.IsPostgres(context);
        public Task<IDbContextTransaction?> BeginTransactionAsync(IAppDbContext context, CancellationToken cancellationToken)
            => inner.BeginTransactionAsync(context, cancellationToken);
        public Task LockRowAsync(IAppDbContext context, FormattableString command, CancellationToken cancellationToken)
            => inner.LockRowAsync(context, command, cancellationToken);
        public async Task<IReadOnlyList<Guid>> LockRowIdsAsync(IAppDbContext context, FormattableString query, CancellationToken cancellationToken)
        {
            var ids = await inner.LockRowIdsAsync(context, query, cancellationToken);
            if (query.Format.Contains("\"TutorProfiles\"", StringComparison.Ordinal))
            {
                onProfileLock();
            }
            return ids;
        }
        public Task LockEnrollmentForSessionAsync(IAppDbContext context, Guid sessionId, CancellationToken cancellationToken)
            => inner.LockEnrollmentForSessionAsync(context, sessionId, cancellationToken);
    }
}
