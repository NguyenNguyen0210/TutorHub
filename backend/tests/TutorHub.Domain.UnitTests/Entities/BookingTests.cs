using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

// Wave 3: package-model lifecycle is Holding → Paid → Cancelled / Expired.
// Pending/Confirmed/Completed legacy states are gone.
public class BookingTests
{
    private static Booking CreateTestBooking(BookingStatus status = BookingStatus.Paid, decimal price = 1_000_000m)
    {
        var now = DateTime.UtcNow;
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid(),
            TotalPrice = price,
            TotalSessions = 5,
            SessionDurationMinutes = 60,
            CreatedAt = now
        };

        switch (status)
        {
            case BookingStatus.Holding:
                break;
            case BookingStatus.Paid:
                booking.MarkPaid(now);
                break;
            case BookingStatus.Expired:
                booking.Expire(now);
                break;
            case BookingStatus.Cancelled:
                booking.Cancel(CancelledBy.Student, "Test setup", now);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, null);
        }

        return booking;
    }

    [Theory]
    [InlineData(BookingStatus.Holding)]
    public void CanCancel_WhenStudentCancelsActiveBooking_ReturnsTrue(BookingStatus status)
    {
        // Arrange
        var booking = CreateTestBooking(status);

        // Act
        var result = booking.CanCancel(CancelledBy.Student);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void CanCancel_WhenStudentCancelsPaidBooking_ReturnsFalse()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Paid);

        // Act
        var result = booking.CanCancel(CancelledBy.Student);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void CanCancel_WhenTutorCancelsPaidBooking_ReturnsFalse()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Paid);

        // Act
        var result = booking.CanCancel(CancelledBy.Tutor);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void CanCancel_WhenTutorTriesToCancelHoldingBooking_ReturnsFalse()
    {
        // Arrange (Tutor cannot cancel holding checkout booking)
        var booking = CreateTestBooking(BookingStatus.Holding);

        // Act
        var result = booking.CanCancel(CancelledBy.Tutor);

        // Assert
        result.Should().BeFalse();
    }

    [Theory]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    public void CanCancel_WhenBookingAlreadyTerminal_ReturnsFalse(BookingStatus terminalStatus)
    {
        // Arrange
        var booking = CreateTestBooking(terminalStatus);

        // Act & Assert
        booking.CanCancel(CancelledBy.Student).Should().BeFalse();
        booking.CanCancel(CancelledBy.Tutor).Should().BeFalse();
        booking.CanCancel(CancelledBy.System).Should().BeFalse();
    }

    [Fact]
    public void Expire_WhenHolding_UpdatesStatusAndCancellationDetails()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Holding);
        var now = DateTime.UtcNow;

        // Act
        booking.Expire(now);

        // Assert
        booking.Status.Should().Be(BookingStatus.Expired);
        booking.CancelledBy.Should().Be(CancelledBy.System);
        booking.CancellationReason.Should().Be("HoldingExpired");
        booking.CancelledAt.Should().Be(now);
    }

    [Fact]
    public void Expire_WhenNotHolding_ThrowsInvalidOperationException()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Paid);
        var now = DateTime.UtcNow;

        // Act
        var act = () => booking.Expire(now);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot expire booking in 'Paid' status.");
    }

    [Fact]
    public void Cancel_WhenEligible_UpdatesStatusAndCancellationDetails()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Holding);
        var now = DateTime.UtcNow;

        // Act
        booking.Cancel(CancelledBy.Student, "Change of plans", now);

        // Assert
        booking.Status.Should().Be(BookingStatus.Cancelled);
        booking.CancelledBy.Should().Be(CancelledBy.Student);
        booking.CancellationReason.Should().Be("Change of plans");
        booking.CancelledAt.Should().Be(now);
    }

    [Fact]
    public void Cancel_WhenNotEligible_ThrowsInvalidOperationException()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Expired);
        var now = DateTime.UtcNow;

        // Act
        var act = () => booking.Cancel(CancelledBy.Student, "Try cancel expired", now);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cannot cancel booking in 'Expired' status.");
    }

    [Fact]
    public void ReactivateForPayment_WhenSystemExpired_ReactivatesToPaid()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Cancelled);
        booking.CancelledBy = CancelledBy.System;
        booking.CancellationReason = "HoldingExpired";
        booking.CancelledAt = DateTime.UtcNow;
        booking.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        var now = DateTime.UtcNow;

        // Act
        booking.ReactivateForPayment(now);

        // Assert
        booking.Status.Should().Be(BookingStatus.Paid);
        booking.CancelledBy.Should().BeNull();
        booking.CancellationReason.Should().BeNull();
        booking.CancelledAt.Should().BeNull();
        booking.HoldingExpiresAt.Should().BeNull();
        booking.ConfirmedAt.Should().Be(now);
    }

    [Fact]
    public void ReactivateForPayment_WhenBookingStatusIsExpired_ReactivatesToPaid()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Holding);
        var now = DateTime.UtcNow;
        booking.Expire(now);

        // Act
        booking.ReactivateForPayment(now);

        // Assert
        booking.Status.Should().Be(BookingStatus.Paid);
        booking.CancelledBy.Should().BeNull();
        booking.CancellationReason.Should().BeNull();
        booking.CancelledAt.Should().BeNull();
        booking.HoldingExpiresAt.Should().BeNull();
        booking.ConfirmedAt.Should().Be(now);
    }

    [Fact]
    public void ReactivateForPayment_WhenCancelledByStudent_Throws()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Cancelled);
        booking.CancelledBy = CancelledBy.Student;

        // Act
        var act = () => booking.ReactivateForPayment(DateTime.UtcNow);

        // Assert
        booking.CanReactivateForPayment().Should().BeFalse();
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void CanCancelAndReactivate_WhenCancelledByAdmin_AllowsCancelHoldingAndBlocksReactivation()
    {
        var booking = CreateTestBooking(BookingStatus.Holding);
        booking.CanCancel(CancelledBy.Admin).Should().BeTrue();

        var now = DateTime.UtcNow;
        booking.Cancel(CancelledBy.Admin, "Admin intervention", now);

        booking.Status.Should().Be(BookingStatus.Cancelled);
        booking.CancelledBy.Should().Be(CancelledBy.Admin);
        booking.CanReactivateForPayment().Should().BeFalse();

        var act = () => booking.ReactivateForPayment(now);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MarkPaid_WhenHolding_TransitionsToPaidClearsHoldingExpiryAndSetsConfirmedAt()
    {
        var booking = CreateTestBooking(BookingStatus.Holding);
        booking.HoldingExpiresAt = DateTime.UtcNow.AddMinutes(15);
        var paidAt = new DateTime(2030, 5, 10, 9, 30, 0, DateTimeKind.Utc);

        booking.MarkPaid(paidAt);

        booking.Status.Should().Be(BookingStatus.Paid);
        booking.HoldingExpiresAt.Should().BeNull();
        booking.ConfirmedAt.Should().Be(paidAt);
    }

    [Theory]
    [InlineData(BookingStatus.Paid)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    public void MarkPaid_WhenNotHolding_ThrowsInvalidOperationException(BookingStatus status)
    {
        var booking = CreateTestBooking(status);

        var act = () => booking.MarkPaid(DateTime.UtcNow);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"Cannot mark booking as paid in '{status}' status.");
    }

    [Fact]
    public void ReactivateForPayment_WhenNotCancelled_Throws()
    {
        // Arrange
        var booking = CreateTestBooking(BookingStatus.Holding);

        // Act
        var act = () => booking.ReactivateForPayment(DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }
}
