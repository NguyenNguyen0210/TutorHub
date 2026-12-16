using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class EnrollmentTests
{
    [Fact]
    public void NewEnrollment_DefaultsToPending()
    {
        // Act
        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            StudentProfileId = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid(),
            TotalPrice = 3_500_000m,
            TotalSessions = 10,
            SessionDurationMinutes = 60,
        };

        // Assert (Pending → Active → Completed / Cancelled)
        enrollment.Status.Should().Be(EnrollmentStatus.Pending);
        enrollment.CompletedSessions.Should().Be(0);
        enrollment.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        enrollment.CompletedAt.Should().BeNull();
        enrollment.CancelledAt.Should().BeNull();
        enrollment.CancellationReason.Should().BeNull();
    }

    [Fact]
    public void Activate_FromPending_TransitionsToActive()
    {
        // Arrange: raw enrollment without helper auto-activation (default Pending).
        var enrollment = CreateRawEnrollment(totalPrice: 1_000_000m, totalSessions: 3);
        enrollment.Status.Should().Be(EnrollmentStatus.Pending);

        // Act
        enrollment.Activate();

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
    }

    [Fact]
    public void Activate_FromActive_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);

        // Act
        var act = () => enrollment.Activate();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot activate an enrollment in 'Active' status. Only Pending enrollments can be activated.");
    }

    [Fact]
    public void RecordCompletedSession_SingleSession_CompletesEnrollment()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 500_000m, totalSessions: 1);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        // Act
        enrollment.RecordCompletedSession(session.Id);

        // Assert
        enrollment.CompletedSessions.Should().Be(1);
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().NotBeNull();
        enrollment.CompletedAt!.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void RecordCompletedSession_PartialCompletion_RemainsActive()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var session1 = enrollment.Sessions.ElementAt(0);
        session1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session1.Complete();

        // Act
        enrollment.RecordCompletedSession(session1.Id);

        // Assert
        enrollment.CompletedSessions.Should().Be(1);
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.CompletedAt.Should().BeNull();
    }

    [Fact]
    public void RecordCompletedSession_AllSessionsDone_TransitionsToCompleted()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        foreach (var s in enrollment.Sessions)
        {
            s.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
            s.Complete();
            enrollment.RecordCompletedSession(s.Id);
        }

        // Assert
        enrollment.CompletedSessions.Should().Be(3);
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public void RecordCompletedSession_CountMatchesActualCompletedSessions()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var session1 = enrollment.Sessions.ElementAt(0);
        var session2 = enrollment.Sessions.ElementAt(1);

        session1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session1.Complete();
        enrollment.RecordCompletedSession(session1.Id);

        session2.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));
        session2.Complete();
        enrollment.RecordCompletedSession(session2.Id);

        // Assert
        enrollment.CompletedSessions.Should().Be(2);
        enrollment.CompletedSessions.Should().Be(enrollment.Sessions.Count(s => s.Status == SessionStatus.Completed));
    }

    [Fact]
    public void RecordCompletedSession_WithACancelledSession_StillCompletesEnrollment()
    {
        // Arrange: 3 sessions, one cancelled, the other two completed.
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var s1 = enrollment.Sessions.ElementAt(0);
        var s2 = enrollment.Sessions.ElementAt(1);
        var s3 = enrollment.Sessions.ElementAt(2);

        s3.Cancel("Student cancelled this session", DateTime.UtcNow);

        s1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        s1.Complete();
        enrollment.RecordCompletedSession(s1.Id);

        s2.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));
        s2.Complete();
        enrollment.RecordCompletedSession(s2.Id);

        // Assert: cancelled session no longer blocks completion.
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().NotBeNull();
        enrollment.CompletedSessions.Should().Be(2);
    }

    [Fact]
    public void EvaluateCompletion_WhenAllSessionsCancelled_RemainsActive()
    {
        // Arrange: every session cancelled is an early termination, not completion.
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 900_000m, totalSessions: 3);
        foreach (var s in enrollment.Sessions)
        {
            s.Cancel("Cancelled", DateTime.UtcNow);
        }

        // Act
        enrollment.EvaluateCompletion();

        // Assert: no delivered session -> stay Active (must go through enrollment cancel).
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.CompletedAt.Should().BeNull();
    }

    [Fact]
    public void EvaluateCompletion_WhenCancelledSessionWasLastUnresolved_Completes()
    {
        // Arrange: 2 completed, 1 remaining scheduled; then the last is cancelled.
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 900_000m, totalSessions: 3);
        var s1 = enrollment.Sessions.ElementAt(0);
        var s2 = enrollment.Sessions.ElementAt(1);
        var s3 = enrollment.Sessions.ElementAt(2);

        s1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        s1.Complete();
        enrollment.RecordCompletedSession(s1.Id);

        s2.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));
        s2.Complete();
        enrollment.RecordCompletedSession(s2.Id);

        // Act: cancel the final unresolved session, then re-evaluate.
        s3.Cancel("Cancelled last session", DateTime.UtcNow);
        enrollment.EvaluateCompletion();

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
    }

    [Fact]
    public void RecordCompletedSession_WhenEnrollmentCancelled_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        enrollment.Cancel("Student changed mind");

        // Act
        var act = () => enrollment.RecordCompletedSession(session.Id);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot record session completion for an enrollment in 'Cancelled' status.");
    }

    [Fact]
    public void RecordCompletedSession_WhenEnrollmentCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 500_000m, totalSessions: 1);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();
        enrollment.RecordCompletedSession(session.Id);

        // Act
        var act = () => enrollment.RecordCompletedSession(session.Id);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot record session completion for an enrollment in 'Completed' status.");
    }

    [Fact]
    public void RecordCompletedSession_WithUnknownSessionId_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var unknownSessionId = Guid.NewGuid();

        // Act
        var act = () => enrollment.RecordCompletedSession(unknownSessionId);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"Session '{unknownSessionId}' does not belong to this enrollment.");
    }

    [Fact]
    public void RecordCompletedSession_WhenSessionNotCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));

        // Act
        var act = () => enrollment.RecordCompletedSession(session.Id);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"Session '{session.Id}' is not in Completed status. Cannot record completion.");
    }

    [Fact]
    public void RecordCompletedSession_DoesNotDoubleCount()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        enrollment.RecordCompletedSession(session.Id);
        enrollment.CompletedSessions.Should().Be(1);

        // Act - re-recording the same completed session
        enrollment.RecordCompletedSession(session.Id);

        // Assert - count must remain 1, not 2
        enrollment.CompletedSessions.Should().Be(1);
    }

    [Fact]
    public void Cancel_FromActive_TransitionsToCancelled()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);

        // Act
        var refund = enrollment.Cancel("Schedule conflict");

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
        enrollment.CancelledAt.Should().NotBeNull();
        enrollment.CancelledAt!.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        enrollment.CancellationReason.Should().Be("Schedule conflict");
        enrollment.CancelledBy.Should().BeNull();
    }

    [Fact]
    public void Cancel_WithCancelledBy_SetsCancelledByCorrectly()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);

        // Act
        var refund = enrollment.Cancel("Tutor unable to teach", CancelledBy.Tutor);

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
        enrollment.CancellationReason.Should().Be("Tutor unable to teach");
        enrollment.CancelledBy.Should().Be(CancelledBy.Tutor);
    }

    [Fact]
    public void Cancel_FromCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 500_000m, totalSessions: 1);
        var session = enrollment.Sessions.First();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();
        enrollment.RecordCompletedSession(session.Id);

        // Act
        var act = () => enrollment.Cancel("Trying to cancel completed");

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel an enrollment in 'Completed' status.");
    }

    [Fact]
    public void Cancel_FromCancelled_ThrowsInvalidOperationException()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        enrollment.Cancel("First cancel");

        // Act
        var act = () => enrollment.Cancel("Second cancel");

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel an enrollment in 'Cancelled' status.");
    }

    [Fact]
    public void Cancel_RefundAmount_EqualsUncompletedEarnings()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);
        // Allocations: [333_333, 333_333, 333_334]
        var session1 = enrollment.Sessions.ElementAt(0);
        session1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session1.Complete();
        enrollment.RecordCompletedSession(session1.Id);

        // Act
        var refund = enrollment.Cancel("Student cancelled remaining");

        // Assert
        // TotalPrice (1_000_000) - Session1 (333_333) = 666_667
        refund.Should().Be(666_667m);
    }

    [Fact]
    public void Cancel_RefundAmount_WhenZeroCompleted_EqualsFullPrice()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 3);

        // Act
        var refund = enrollment.Cancel("Immediate cancel");

        // Assert
        refund.Should().Be(1_000_000m);
    }

    [Fact]
    public void Cancel_CancelsAllNonCompletedSessions()
    {
        // Arrange
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 1_000_000m, totalSessions: 4);
        var s1 = enrollment.Sessions.ElementAt(0);
        var s2 = enrollment.Sessions.ElementAt(1);
        var s3 = enrollment.Sessions.ElementAt(2);
        var s4 = enrollment.Sessions.ElementAt(3);

        s1.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        s1.Complete();
        enrollment.RecordCompletedSession(s1.Id);

        s2.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));
        s3.Schedule(DateTime.UtcNow.AddDays(3), DateTime.UtcNow.AddDays(3).AddHours(1));
        // s4 is Unscheduled

        // Act
        enrollment.Cancel("Cancel rest");

        // Assert
        s1.Status.Should().Be(SessionStatus.Completed);
        s2.Status.Should().Be(SessionStatus.Cancelled);
        s3.Status.Should().Be(SessionStatus.Cancelled);
        s4.Status.Should().Be(SessionStatus.Cancelled);
    }

    [Fact]
    public void Cancel_WhenOneSessionAlreadyStarted_LeavesAllStatesUnchanged()
    {
        var now = DateTime.UtcNow;
        var enrollment = CreateEnrollmentWithSessions(900_000m, 3);
        var future = enrollment.Sessions.ElementAt(0);
        var started = enrollment.Sessions.ElementAt(1);
        var unscheduled = enrollment.Sessions.ElementAt(2);
        future.Schedule(now.AddDays(1), now.AddDays(1).AddHours(1));
        started.Schedule(now.AddHours(-2), now.AddHours(-1));

        var act = () => enrollment.Cancel("Cancel remaining sessions", CancelledBy.Student, now);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that has already started.");
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.CancelledAt.Should().BeNull();
        enrollment.CancellationReason.Should().BeNull();
        enrollment.CancelledBy.Should().BeNull();
        future.Status.Should().Be(SessionStatus.Scheduled);
        started.Status.Should().Be(SessionStatus.Scheduled);
        unscheduled.Status.Should().Be(SessionStatus.Unscheduled);
    }

    [Fact]
    public void Cancel_WhenOneSessionAwaitsPayout_LeavesOtherSessionsUntouched()
    {
        var now = DateTime.UtcNow;
        var enrollment = CreateEnrollmentWithSessions(600_000m, 2);
        var awaiting = enrollment.Sessions.ElementAt(1);
        awaiting.Schedule(now.AddHours(-2), now.AddHours(-1));
        awaiting.TryStartGracePeriod(now, TimeSpan.FromHours(12)).Should().BeTrue();

        var act = () => enrollment.Cancel("Cancel remaining sessions", CancelledBy.Tutor, now);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that is awaiting payout. Use issue report instead.");
        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        enrollment.CancelledAt.Should().BeNull();
        enrollment.Sessions.ElementAt(0).Status.Should().Be(SessionStatus.Unscheduled);
        awaiting.Status.Should().Be(SessionStatus.AwaitingPayout);
    }

    // Raw enrollment in default Pending state, without auto-activation.
    private static Enrollment CreateRawEnrollment(decimal totalPrice, int totalSessions)
    {
        var enrollmentId = Guid.NewGuid();
        var allocations = EnrollmentSessionAllocator.Allocate(totalPrice, totalSessions);

        var sessions = new List<Session>();
        for (var i = 0; i < totalSessions; i++)
        {
            sessions.Add(new Session
            {
                Id = Guid.NewGuid(),
                EnrollmentId = enrollmentId,
                SessionNumber = i + 1,
                SessionPrice = allocations[i]
            });
        }

        return new Enrollment
        {
            Id = enrollmentId,
            BookingId = Guid.NewGuid(),
            StudentProfileId = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid(),
            TotalPrice = totalPrice,
            TotalSessions = totalSessions,
            SessionDurationMinutes = 60,
            Sessions = sessions
        };
    }

    [Fact]
    public void RecordCompletedSession_WhenFinalSessionCompleted_UsesInjectedTimestamp()
    {
        // Arrange: simulated clock 13 hours ahead of wall-clock time
        var simulatedNow = new DateTime(2031, 4, 20, 21, 0, 0, DateTimeKind.Utc);
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 200_000m, totalSessions: 1);
        var session = enrollment.Sessions.Single();
        session.Schedule(simulatedNow.AddHours(-15), simulatedNow.AddHours(-14));
        session.TryStartGracePeriod(simulatedNow.AddHours(-13), TimeSpan.FromHours(12));
        session.AutoComplete(simulatedNow);

        // Act
        enrollment.RecordCompletedSession(session.Id, simulatedNow);

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().Be(simulatedNow);
        enrollment.CompletedAt.Should().Be(session.CompletedAt);
    }

    [Fact]
    public void EvaluateCompletion_WhenCompletedViaLastCancelledSession_UsesInjectedTimestamp()
    {
        // Arrange
        var simulatedNow = new DateTime(2031, 5, 1, 15, 30, 0, DateTimeKind.Utc);
        var enrollment = CreateEnrollmentWithSessions(totalPrice: 400_000m, totalSessions: 2);
        var s1 = enrollment.Sessions.ElementAt(0);
        var s2 = enrollment.Sessions.ElementAt(1);
        s1.Schedule(simulatedNow.AddDays(-2), simulatedNow.AddDays(-2).AddHours(1));
        s1.Complete();
        enrollment.RecordCompletedSession(s1.Id, simulatedNow.AddDays(-1));
        s2.Cancel("Cannot attend", simulatedNow);

        // Act
        enrollment.EvaluateCompletion(simulatedNow);

        // Assert
        enrollment.Status.Should().Be(EnrollmentStatus.Completed);
        enrollment.CompletedAt.Should().Be(simulatedNow);
    }

    private static Enrollment CreateEnrollmentWithSessions(decimal totalPrice, int totalSessions)
    {
        var enrollment = CreateRawEnrollment(totalPrice, totalSessions);

        // tests exercise the Active lifecycle, so activate after creation.
        enrollment.Activate();

        return enrollment;
    }
}
