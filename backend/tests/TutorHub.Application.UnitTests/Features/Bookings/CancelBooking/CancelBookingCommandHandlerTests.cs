using System.Net;
using FluentAssertions;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Bookings.CancelBooking;

public class CancelBookingCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly CancelBookingCommandHandler _handler;

    public CancelBookingCommandHandlerTests()
    {
        _handler = new CancelBookingCommandHandler(_contextMock.Object, StubClock.Instance, _currentUser, NoOpTransactionLock.Instance);
    }

    [Fact]
    public async Task Handle_WhenStudentCancelsHoldingBooking_ShouldCancelAndSave()
    {
        // Arrange - Setup a holding booking
        var booking = new BookingBuilder()
            .WithStatus(BookingStatus.Holding)
            .Build();

        var studentUserId = booking.StudentProfile.UserId;
        _currentUser.Set(studentUserId, UserRole.Student);
        var bookingsList = new List<Booking> { booking };
        var walletsList = new List<Wallet>();
        var transactionsList = new List<Transaction>();

        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(walletsList).Object);
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactionsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new CancelBookingCommand(booking.Id, "Schedule conflict");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(BookingStatus.Cancelled);
        result.CancelledBy.Should().Be(CancelledBy.Student);
        result.CancellationReason.Should().Be("Schedule conflict");

        booking.Status.Should().Be(BookingStatus.Cancelled);
        booking.CancelledBy.Should().Be(CancelledBy.Student);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenStudentCancelsPaidBooking_ShouldThrowConflict()
    {
        // Arrange
        var booking = new BookingBuilder()
            .WithStatus(BookingStatus.Paid)
            .Build();

        var studentUserId = booking.StudentProfile.UserId;
        _currentUser.Set(studentUserId, UserRole.Student);
        var bookingsList = new List<Booking> { booking };
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);

        var command = new CancelBookingCommand(booking.Id, "Paid cancel");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Conflict);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenHoldingBookingCancelled_PreservesAttemptForLateCallback()
    {
        // Arrange
        var bookingId = Guid.NewGuid();

        var transaction = new TransactionBuilder()
            .WithBookingId(bookingId)
            .WithStatus(TransactionStatus.Held)
            .Build();

        var booking = new BookingBuilder()
            .WithId(bookingId)
            .WithStatus(BookingStatus.Holding)
            .WithTransaction(transaction)
            .Build();

        var tutorWallet = new WalletBuilder()
            .WithTutorProfileId(booking.TutorProfileId)
            .WithBalances(pending: 200_000m, available: 0m)
            .Build();

        var bookingsList = new List<Booking> { booking };
        var walletsList = new List<Wallet> { tutorWallet };
        var transactionsList = new List<Transaction> { transaction };

        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(walletsList).Object);
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactionsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var studentUserId = booking.StudentProfile.UserId;
        _currentUser.Set(studentUserId, UserRole.Student);
        var command = new CancelBookingCommand(booking.Id, "Emergency cancel");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(BookingStatus.Cancelled);

        booking.Status.Should().Be(BookingStatus.Cancelled);
        transaction.Status.Should().Be(TransactionStatus.Held);
        tutorWallet.PendingBalance.Should().Be(200_000m);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenBookingDoesNotExist_ShouldThrowNotFoundException()
    {
        // Arrange
        var bookingsList = new List<Booking>();
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);

        var nonExistentId = Guid.NewGuid();
        _currentUser.Set(Guid.NewGuid(), UserRole.Student);
        var command = new CancelBookingCommand(nonExistentId, "Reason");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<NotFoundException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenUserIsNotParticipant_ShouldThrowForbiddenException()
    {
        // Arrange - Booking exists with separate Student and Tutor users
        var booking = new BookingBuilder()
            .WithStatus(BookingStatus.Paid)
            .Build();

        var bookingsList = new List<Booking> { booking };
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);

        var unauthorizedUserId = Guid.NewGuid();
        _currentUser.Set(unauthorizedUserId, UserRole.Student);
        var command = new CancelBookingCommand(booking.Id, "Intruder cancel");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ForbiddenException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenBookingAlreadyCancelled_ShouldThrowConflictException()
    {
        // Arrange - Booking is already cancelled and cannot be cancelled again
        // (Wave 3: Completed state gone; terminal states are Cancelled/Expired)
        var booking = new BookingBuilder()
            .WithStatus(BookingStatus.Cancelled)
            .Build();

        var bookingsList = new List<Booking> { booking };
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);

        var studentUserId = booking.StudentProfile.UserId;
        _currentUser.Set(studentUserId, UserRole.Student);
        var command = new CancelBookingCommand(booking.Id, "Cannot cancel twice");

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Conflict);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenAdminCancelsHoldingBooking_RecordsCancelledByAdminAndHandlesNullSubject()
    {
        var booking = new BookingBuilder()
            .WithStatus(BookingStatus.Holding)
            .Build();
        booking.Subject = null!;

        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(new List<Booking> { booking }).Object);
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction>()).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await _handler.Handle(new CancelBookingCommand(booking.Id, "Admin manual cancel"), CancellationToken.None);

        result.Status.Should().Be(BookingStatus.Cancelled);
        result.CancelledBy.Should().Be(CancelledBy.Admin);
        result.SubjectName.Should().Be(TutorHub.Application.Features.Bookings.DTOs.BookingMapper.UnavailableSubjectFallback);
        booking.CancelledBy.Should().Be(CancelledBy.Admin);
    }
}
