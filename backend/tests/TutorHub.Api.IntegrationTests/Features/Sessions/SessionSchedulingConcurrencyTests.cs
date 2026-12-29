using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.Sessions.ScheduleSession;
using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;
using TutorHub.Application.Features.Tutors.GetTutorBusySlots;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Scheduling & regression integration tests:
/// - Adjacent half-open intervals [Start, End) do not overlap
/// - Batch all-or-nothing rollback on single invalid item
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
}
