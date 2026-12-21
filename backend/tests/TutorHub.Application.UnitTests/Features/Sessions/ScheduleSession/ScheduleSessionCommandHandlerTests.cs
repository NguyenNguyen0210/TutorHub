using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Sessions.ScheduleSession;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Application.Options;

namespace TutorHub.Application.UnitTests.Features.Sessions.ScheduleSession;

public class ScheduleSessionCommandHandlerTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly StubCurrentUserService _currentUserService = new();
    private readonly IOptions<SchedulingOptions> _schedulingOptions = Microsoft.Extensions.Options.Options.Create(new SchedulingOptions());
    private readonly StubClock _clock;
    private readonly DateTime _fixedNow = new(2026, 9, 26, 10, 0, 0, DateTimeKind.Utc);

    public ScheduleSessionCommandHandlerTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _context = new AppDbContext(options);
        _clock = new StubClock(_fixedNow);
    }

    public void Dispose() => _context.Dispose();

    private ScheduleSessionCommandHandler CreateHandler() =>
        new(new RecordingEmailSender().CreateService(_context), _context, _currentUserService, _clock, new SessionSchedulePolicy(_schedulingOptions, _clock), NoOpTransactionLock.Instance);

    private async Task<(Session session, Enrollment enrollment, User studentUser, User tutorUser)> SeedAggregateAsync(
        DateTime? preScheduleStart = null)
    {
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).WithStatus(AccountStatus.Active).Build();
        var tutorProfile = new TutorProfileBuilder().WithUser(tutorUser).Build();

        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            SubjectId = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            TotalPrice = 1_000_000m,
            TotalSessions = 3,
            SessionDurationMinutes = 60,
        };
        enrollment.Activate();

        var session = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = enrollment,
            SessionNumber = 1,
            SessionPrice = 333_333m
        };
        if (preScheduleStart.HasValue)
        {
            session.Schedule(preScheduleStart.Value, preScheduleStart.Value.AddHours(1), _fixedNow);
            if (Reminder.ForClass(session.Id, preScheduleStart.Value, _fixedNow) is { } pending)
                _context.Reminders.Add(pending);
        }
        enrollment.Sessions.Add(session);

        _context.Enrollments.Add(enrollment);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return (session, enrollment, studentUser, tutorUser);
    }

    [Fact]
    public async Task Handle_WhenStudentSchedulesUnscheduledSession_ThrowsForbiddenException()
    {
        var (session, _, studentUser, _) = await SeedAggregateAsync();
        _currentUserService.Set(studentUser.Id, UserRole.Student);
        var start = _fixedNow.AddDays(2);
        var command = new ScheduleSessionCommand(session.Id, start, start.AddHours(1));

        var act = () => CreateHandler().Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_WhenTutorSchedulesInsideNoticeWindow_ThrowsBadRequestException()
    {
        var (session, _, _, tutorUser) = await SeedAggregateAsync();
        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var start = _fixedNow.AddHours(1);
        var command = new ScheduleSessionCommand(session.Id, start, start.AddHours(1));

        var act = () => CreateHandler().Handle(command, CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("2"));
    }

    [Fact]
    public async Task Handle_WhenTutorSchedulesUnscheduledSessionWithValidTime_SchedulesSession()
    {
        var (session, _, _, tutorUser) = await SeedAggregateAsync();
        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var start = _fixedNow.AddDays(2);
        var command = new ScheduleSessionCommand(session.Id, start, start.AddHours(1));

        var result = await CreateHandler().Handle(command, CancellationToken.None);

        result.Should().NotBeNull();
        result.Status.Should().Be(SessionStatus.Scheduled);
        result.StartAt.Should().Be(start);
        result.EndAt.Should().Be(start.AddHours(1));
        var reloaded = await _context.Sessions.FindAsync(session.Id);
        reloaded!.Status.Should().Be(SessionStatus.Scheduled);
        reloaded.StartAt.Should().Be(start);
    }

    [Fact]
    public async Task Handle_WhenTutorReschedulesScheduledSession_UpdatesTimesAndStaysScheduled()
    {
        var oldStart = _fixedNow.AddDays(2);
        var (session, _, _, tutorUser) = await SeedAggregateAsync(preScheduleStart: oldStart);
        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var newStart = _fixedNow.AddDays(3);
        var command = new ScheduleSessionCommand(session.Id, newStart, newStart.AddHours(1));

        var result = await CreateHandler().Handle(command, CancellationToken.None);

        result.Status.Should().Be(SessionStatus.Scheduled);
        result.StartAt.Should().Be(newStart);
        result.EndAt.Should().Be(newStart.AddHours(1));
        var reloaded = await _context.Sessions.FindAsync(session.Id);
        reloaded!.Status.Should().Be(SessionStatus.Scheduled);
        reloaded.StartAt.Should().Be(newStart);
    }

    [Fact]
    public async Task Handle_WhenNewTimeOverlapsOwnOtherSession_ThrowsConflictException()
    {
        var (session, enrollment, _, tutorUser) = await SeedAggregateAsync();
        var overlapStart = _fixedNow.AddDays(2).AddMinutes(30);
        var other = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = null!,
            SessionNumber = 2,
            SessionPrice = 333_333m
        };
        other.Schedule(overlapStart, overlapStart.AddHours(1));
        _context.Sessions.Add(other);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var start = _fixedNow.AddDays(2);
        var command = new ScheduleSessionCommand(session.Id, start, start.AddHours(1));

        var act = () => CreateHandler().Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Theory]
    [InlineData("10:00", "12:00", "10:30", "11:30", true)]  // Proposed wraps existing
    [InlineData("10:30", "11:30", "10:00", "12:00", true)]  // Proposed is inside existing
    [InlineData("10:00", "11:30", "11:00", "12:00", true)]  // Proposed overlaps start of existing
    [InlineData("11:00", "12:30", "10:00", "11:30", true)]  // Proposed overlaps end of existing
    [InlineData("10:00", "11:00", "10:00", "11:00", true)]  // Exact match
    [InlineData("09:00", "10:00", "10:00", "11:00", false)] // Adjacent before (touches at 10:00)
    [InlineData("11:00", "12:00", "10:00", "11:00", false)] // Adjacent after (touches at 11:00)
    [InlineData("08:00", "09:00", "10:00", "11:00", false)] // Disjoint before
    [InlineData("12:00", "13:00", "10:00", "11:00", false)] // Disjoint after
    public async Task Handle_EvaluatesHalfOpenIntervalOverlapAgainstExistingScheduledSession(
        string propStart, string propEnd, string existStart, string existEnd, bool expectedOverlap)
    {
        var proposedStart = DateTime.Parse($"2026-09-29T{propStart}:00Z").ToUniversalTime();
        var proposedEnd = DateTime.Parse($"2026-09-29T{propEnd}:00Z").ToUniversalTime();
        var existingStart = DateTime.Parse($"2026-09-29T{existStart}:00Z").ToUniversalTime();
        var existingEnd = DateTime.Parse($"2026-09-29T{existEnd}:00Z").ToUniversalTime();

        var (session, enrollment, _, tutorUser) = await SeedAggregateAsync();
        var trackedEnrollment = await _context.Enrollments.FindAsync(enrollment.Id);
        trackedEnrollment!.SessionDurationMinutes = (int)(proposedEnd - proposedStart).TotalMinutes;

        var existing = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = enrollment.Id,
            Enrollment = null!,
            SessionNumber = 2,
            SessionPrice = 333_333m
        };
        existing.Schedule(existingStart, existingEnd);
        _context.Sessions.Add(existing);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var command = new ScheduleSessionCommand(session.Id, proposedStart, proposedEnd);

        if (expectedOverlap)
        {
            var act = () => CreateHandler().Handle(command, CancellationToken.None);
            await act.Should().ThrowAsync<ConflictException>();
        }
        else
        {
            var result = await CreateHandler().Handle(command, CancellationToken.None);
            result.Status.Should().Be(SessionStatus.Scheduled);
            result.StartAt.Should().Be(proposedStart);
            result.EndAt.Should().Be(proposedEnd);
        }
    }
    [Theory]
    [InlineData(-2)]
    [InlineData(-0.5)]
    [InlineData(1)]
    public async Task Reschedule_RejectsOldScheduleInsideNoticeWindow_WithoutChangingIt(double oldStartHours)
    {
        var oldStart = _fixedNow.AddHours(oldStartHours);
        var (session, _, _, tutorUser) = await SeedAggregateAsync(oldStart);
        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var newStart = _fixedNow.AddDays(1);
        var act = () => CreateHandler().Handle(new ScheduleSessionCommand(session.Id, newStart, newStart.AddHours(1)), CancellationToken.None);
        await act.Should().ThrowAsync<BadRequestException>();
        (await _context.Sessions.FindAsync(session.Id))!.StartAt.Should().Be(oldStart);
        (await _context.Notifications.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Reschedule_UpdatesTimesAndReminder_AndNotifiesBothParticipants()
    {
        var oldStart = _fixedNow.AddDays(2);
        var (session, _, _, tutorUser) = await SeedAggregateAsync(oldStart);
        _currentUserService.Set(tutorUser.Id, UserRole.Tutor);
        var newStart = _fixedNow.AddDays(3);
        await CreateHandler().Handle(new ScheduleSessionCommand(session.Id, newStart, newStart.AddHours(1)), CancellationToken.None);
        var messages = await _context.Notifications.ToListAsync();
        messages.Should().NotContain(m => m.Type == "SessionScheduled");
        messages.Count(m => m.Type == "SessionRescheduled").Should().Be(2);
        session = await _context.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        session.StartAt.Should().Be(newStart);
        session.EndAt.Should().Be(newStart.AddHours(1));
        var reminders = await _context.Reminders.AsNoTracking().Where(r => r.SessionId == session.Id).ToListAsync();
        reminders.Should().HaveCount(2);
        reminders.Should().ContainSingle(r => r.Status == ReminderStatus.Cancelled && r.DueAt == oldStart.AddHours(-24));
        reminders.Should().ContainSingle(r => r.Status == ReminderStatus.Pending && r.DueAt == newStart.AddHours(-24));
    }

    [Theory]
    [InlineData(23)]
    [InlineData(24)]
    public async Task Reschedule_WithinOneDay_CancelsOldReminderWithoutCreatingAnother(int hours)
    {
        var (session, _, _, tutor) = await SeedAggregateAsync(_fixedNow.AddDays(3));
        _currentUserService.Set(tutor.Id, UserRole.Tutor);
        var start = _fixedNow.AddHours(hours);
        await CreateHandler().Handle(new ScheduleSessionCommand(session.Id, start, start.AddHours(1)), CancellationToken.None);

        (await _context.Reminders.AsNoTracking().SingleAsync()).Status.Should().Be(ReminderStatus.Cancelled);
    }
}
