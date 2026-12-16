using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class SessionTests
{
    [Fact]
    public void NewSession_DefaultsToUnscheduled()
    {
        // Act
        var session = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = Guid.NewGuid(),
            SessionNumber = 1,
            SessionPrice = 350_000m
        };

        // Assert
        session.Status.Should().Be(SessionStatus.Unscheduled);
        session.StartAt.Should().BeNull();
        session.EndAt.Should().BeNull();
        session.IsPayoutReleased.Should().BeFalse();
        session.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        session.UpdatedAt.Should().BeNull();
        session.CompletedAt.Should().BeNull();
        session.CancelledAt.Should().BeNull();
    }

    [Fact]
    public void Schedule_FromUnscheduled_TransitionsToScheduled()
    {
        // Arrange
        var session = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = Guid.NewGuid(),
            SessionNumber = 1,
            SessionPrice = 350_000m
        };
        var startAt = DateTime.UtcNow.AddDays(1);
        var endAt = startAt.AddHours(1);

        // Act
        session.Schedule(startAt, endAt);

        // Assert
        session.Status.Should().Be(SessionStatus.Scheduled);
        session.StartAt.Should().Be(startAt);
        session.EndAt.Should().Be(endAt);
        session.UpdatedAt.Should().NotBeNull();
        session.UpdatedAt!.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Schedule_FromScheduled_AllowsReschedule()
    {
        // Arrange
        var session = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = Guid.NewGuid(),
            SessionNumber = 1,
            SessionPrice = 350_000m
        };
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));

        var newStartAt = DateTime.UtcNow.AddDays(2);
        var newEndAt = newStartAt.AddHours(2);

        // Act
        session.Schedule(newStartAt, newEndAt);

        // Assert
        session.Status.Should().Be(SessionStatus.Scheduled);
        session.StartAt.Should().Be(newStartAt);
        session.EndAt.Should().Be(newEndAt);
    }

    [Fact]
    public void Schedule_EndBeforeStart_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        var startAt = DateTime.UtcNow.AddDays(1);
        var endAt = startAt.AddHours(-1);

        // Act
        var act = () => session.Schedule(startAt, endAt);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Session EndAt must be after StartAt.");
    }

    [Fact]
    public void Schedule_EndEqualsStart_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        var sameTime = DateTime.UtcNow.AddDays(1);

        // Act
        var act = () => session.Schedule(sameTime, sameTime);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Session EndAt must be after StartAt.");
    }

    [Fact]
    public void Schedule_FromCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        // Act
        var act = () => session.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot reschedule a completed session.");
    }

    [Fact]
    public void Schedule_FromCancelled_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.CancelFromEnrollment();

        // Act
        var act = () => session.Schedule(DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(2).AddHours(1));

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot reschedule a cancelled session.");
    }

    [Fact]
    public void Complete_FromScheduled_TransitionsToCompleted()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));

        // Act
        session.Complete();

        // Assert
        session.Status.Should().Be(SessionStatus.Completed);
        session.IsPayoutReleased.Should().BeTrue();
        session.CompletedAt.Should().NotBeNull();
        session.CompletedAt!.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        session.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Complete_SetsIsPayoutReleasedTrue()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));

        // Act
        session.Complete();

        // Assert
        session.IsPayoutReleased.Should().BeTrue();
    }

    [Fact]
    public void Complete_FromUnscheduled_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();

        // Act
        var act = () => session.Complete();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot complete a session in 'Unscheduled' status. Session must be Scheduled.");
    }

    [Fact]
    public void Complete_FromCancelled_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.CancelFromEnrollment();

        // Act
        var act = () => session.Complete();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot complete a session in 'Cancelled' status. Session must be Scheduled.");
    }

    [Fact]
    public void Complete_WhenAlreadyPayoutReleased_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        // Act
        var act = () => session.Complete();

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void CancelFromEnrollment_FromUnscheduled_Cancels()
    {
        // Arrange
        var session = new Session();

        // Act
        session.CancelFromEnrollment();

        // Assert
        session.Status.Should().Be(SessionStatus.Cancelled);
        session.CancelledAt.Should().NotBeNull();
        session.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void CancelFromEnrollment_FromScheduled_Cancels()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));

        // Act
        session.CancelFromEnrollment();

        // Assert
        session.Status.Should().Be(SessionStatus.Cancelled);
        session.CancelledAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    public void CancelFromEnrollment_WhenScheduledSessionAlreadyStarted_RejectsCancellation(int startOffsetHours)
    {
        var now = DateTime.UtcNow;
        var session = new Session();
        session.Schedule(now.AddHours(startOffsetHours), now.AddHours(startOffsetHours + 1));

        var act = () => session.CancelFromEnrollment(now);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that has already started.");
        session.Status.Should().Be(SessionStatus.Scheduled);
        session.CancelledAt.Should().BeNull();
    }

    [Fact]
    public void CancelFromEnrollment_WhenAwaitingPayout_DoesNotCancelEscrow()
    {
        var now = DateTime.UtcNow;
        var session = new Session();
        session.Schedule(now.AddHours(-2), now.AddHours(-1));
        session.TryStartGracePeriod(now, TimeSpan.FromHours(12)).Should().BeTrue();

        var act = () => session.CancelFromEnrollment(now);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that is awaiting payout. Use issue report instead.");
        session.Status.Should().Be(SessionStatus.AwaitingPayout);
        session.CancelledAt.Should().BeNull();
    }

    [Fact]
    public void CancelFromEnrollment_FromCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        // Act
        var act = () => session.CancelFromEnrollment();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a completed session.");
    }

    [Fact]
    public void Cancel_FromUnscheduled_TransitionsToCancelled()
    {
        // Arrange
        var session = new Session();
        var now = DateTime.UtcNow;

        // Act
        session.Cancel("Student requested cancellation", now);

        // Assert
        session.Status.Should().Be(SessionStatus.Cancelled);
        session.ResolutionNotes.Should().Be("Student requested cancellation");
        session.ResolutionSource.Should().Be("SingleSessionCancel");
        session.CancelledAt.Should().Be(now);
    }

    [Fact]
    public void Cancel_FromFutureScheduled_TransitionsToCancelled()
    {
        // Arrange
        var session = new Session();
        var now = DateTime.UtcNow;
        session.Schedule(now.AddDays(2), now.AddDays(2).AddHours(1));

        // Act
        session.Cancel("Tutor emergency", now);

        // Assert
        session.Status.Should().Be(SessionStatus.Cancelled);
        session.ResolutionNotes.Should().Be("Tutor emergency");
        session.ResolutionSource.Should().Be("SingleSessionCancel");
        session.CancelledAt.Should().Be(now);
    }

    [Fact]
    public void Cancel_FromPastScheduled_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        var now = DateTime.UtcNow;
        session.Schedule(now.AddDays(-1), now.AddDays(-1).AddHours(1));

        // Act
        var act = () => session.Cancel("Trying to cancel past session", now);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a session that has already started.");
    }

    [Fact]
    public void Cancel_FromCompleted_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        session.Schedule(DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(1).AddHours(1));
        session.Complete();

        // Act
        var act = () => session.Cancel("Session already completed", DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel a completed session.");
    }

    [Fact]
    public void Cancel_FromAlreadyCancelled_ThrowsInvalidOperationException()
    {
        // Arrange
        var session = new Session();
        var now = DateTime.UtcNow;
        session.Cancel("First cancellation", now);

        // Act
        var act = () => session.Cancel("Second cancellation", now);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Session is already cancelled.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Cancel_WithoutReason_ThrowsArgumentException(string? invalidReason)
    {
        // Arrange
        var session = new Session();

        // Act
        var act = () => session.Cancel(invalidReason!, DateTime.UtcNow);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithMessage("*Cancellation reason is required.*");
    }

    [Fact]
    public void ClearIssueReport_AfterAdminDismissal_UnblocksTheAutoPayoutPath()
    {
        // Arrange: session ended, grace period running, student reported an issue.
        var now = DateTime.UtcNow;
        var session = new Session
        {
            Id = Guid.NewGuid(),
            EnrollmentId = Guid.NewGuid(),
            SessionNumber = 1,
            SessionPrice = 300_000m
        };
        session.Schedule(now.AddHours(-2), now.AddHours(-1), now);
        session.TryStartGracePeriod(now, TimeSpan.FromHours(12)).Should().BeTrue();
        session.ReportIssue(Guid.NewGuid(), "QualityConcern", "Buổi học không diễn ra như mô tả.", now);

        // An active issue report must freeze settlement.
        session.Invoking(s => s.AutoComplete(now.AddHours(13))).Should().Throw<InvalidOperationException>();

        // Act: admin dismisses the dispute without a financial change.
        session.ClearIssueReport(now.AddMinutes(5));

        // Assert: the session stays pre-release, and the normal 12h job can now pay out.
        session.Status.Should().Be(SessionStatus.AwaitingPayout);
        session.HasIssueReport.Should().BeFalse();
        session.Invoking(s => s.AutoComplete(now.AddHours(13))).Should().NotThrow();
        session.Status.Should().Be(SessionStatus.Completed);
        session.IsPayoutReleased.Should().BeTrue();
    }

    [Fact]
    public void BlockPayout_And_UnblockPayout_IsolatesSystemBlockFromHasIssueReport()
    {
        var now = new DateTime(2026, 4, 15, 10, 0, 0, DateTimeKind.Utc);
        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = Guid.NewGuid(), SessionNumber = 1 };
        session.Schedule(now.AddHours(-2), now.AddHours(-1), now.AddDays(-1));
        session.TryStartGracePeriod(now, TimeSpan.FromHours(12)).Should().BeTrue();

        session.BlockPayout("  Escrow shortfall detected  ", now.AddHours(12));

        session.HasIssueReport.Should().BeFalse();
        session.IsPayoutBlocked.Should().BeTrue();
        session.PayoutBlockedReason.Should().Be("Escrow shortfall detected");
        session.Invoking(s => s.AutoComplete(now.AddHours(12)))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*blocked*");

        session.UnblockPayout(now.AddHours(13));
        session.IsPayoutBlocked.Should().BeFalse();
        session.PayoutBlockedReason.Should().BeNull();
        session.Invoking(s => s.UnblockPayout(now.AddHours(13)))
            .Should().Throw<InvalidOperationException>();

        session.AutoComplete(now.AddHours(13));
        session.Status.Should().Be(SessionStatus.Completed);
        session.IsPayoutReleased.Should().BeTrue();
    }
}

