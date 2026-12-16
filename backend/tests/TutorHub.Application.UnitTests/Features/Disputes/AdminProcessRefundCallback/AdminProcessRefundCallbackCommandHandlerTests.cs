using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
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
using TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Disputes.AdminProcessRefundCallback;

public class AdminProcessRefundCallbackCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IAuditLogService> _auditLogServiceMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly Mock<IDbContextTransaction> _txMock = new();
    private readonly AdminProcessRefundCallbackCommandHandler _handler;

    public AdminProcessRefundCallbackCommandHandlerTests()
    {
        var facadeMock = new Mock<DatabaseFacade>(new Mock<DbContext>(new DbContextOptions<DbContext>()).Object);
        facadeMock.Setup(f => f.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(_txMock.Object);
        _contextMock.Setup(c => c.Database).Returns(facadeMock.Object);

        _handler = new AdminProcessRefundCallbackCommandHandler(_contextMock.Object, StubClock.Instance, _auditLogServiceMock.Object, _currentUser);
    }

    [Fact]
    public async Task Handle_WhenProviderConfirmsSuccess_TransitionsRefundToSucceeded()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.StudentRefund,
            Amount = 1_000_000m,
            PaymentGatewayRef = "LateIpnRefund-original-payment-id",
            SettlementRequired = true, Status = TransactionStatus.Pending
        };

        var transactions = new List<Transaction> { refundTx };
        var disputes = new List<Dispute>();
        var bookings = new List<Booking>();
        var outbox = new List<OutboxMessage>();

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookings).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outbox).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: refundTx.Id,
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "VNPAY-REF-999",
            FailureReason: null
        );

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(TransactionStatus.Succeeded);
        result.SettlementRequired.Should().BeFalse();
        refundTx.Status.Should().Be(TransactionStatus.Succeeded);
        refundTx.PaymentGatewayRef.Should().Be("LateIpnRefund-original-payment-id");
        refundTx.ExternalSettlementRef.Should().Be("VNPAY-REF-999");
        refundTx.RefundedAt.Should().NotBeNull();

        _auditLogServiceMock.Verify(a => a.LogAsync(
            "RefundSettlementSucceeded",
            "Transaction",
            refundTx.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            null,
            null,
            null,
            It.IsAny<CancellationToken>()), Times.Once);

        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenSucceeded_RoutesRefundEventToStudentUserId_NotProfileId()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var studentUserId = Guid.NewGuid();
        var studentProfileId = Guid.NewGuid();

        var studentProfile = new StudentProfile
        {
            Id = studentProfileId,
            UserId = studentUserId
        };
        var enrollment = new Enrollment { Id = Guid.NewGuid() };
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfile = studentProfile,
            Enrollment = enrollment
        };

        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            Type = TransactionType.StudentRefund,
            Amount = 500_000m,
            SettlementRequired = true, Status = TransactionStatus.Pending
        };

        var outbox = new List<OutboxMessage>();
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(new List<Booking> { booking }).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outbox).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: refundTx.Id,
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "PROV-1",
            FailureReason: null);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert: outbox event may target the UserId, never the StudentProfile Id.
        outbox.Should().HaveCount(1);
        outbox[0].EventType.Should().Be("RefundCompleted");
        outbox[0].Payload.Should().Contain(studentUserId.ToString());
        outbox[0].Payload.Should().NotContain(studentProfileId.ToString());
        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenProviderSettlementFails_MarksRefundFailed_MaintainsInternalObligation_DoesNotRevertTutorDebit()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);
        var dispute = new Dispute
        {
            Id = Guid.NewGuid()
        };
        dispute.ResolveByAdmin(adminId, DisputeResolutionDecision.StudentWinsFullRefund, "Admin resolved", DateTime.UtcNow);

        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            DisputeId = dispute.Id,
            Type = TransactionType.StudentRefund,
            Amount = 1_000_000m,
            SettlementRequired = true, Status = TransactionStatus.Pending
        };

        var transactions = new List<Transaction> { refundTx };
        var disputes = new List<Dispute> { dispute };
        var bookings = new List<Booking>();
        var outbox = new List<OutboxMessage>();

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookings).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(outbox).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: refundTx.Id,
            Outcome: TransactionStatus.Failed,
            ProviderReference: null,
            FailureReason: "Card expired or account closed"
        );

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(TransactionStatus.Failed);
        result.SettlementRequired.Should().BeTrue();
        refundTx.Status.Should().Be(TransactionStatus.Failed);
        refundTx.SettlementRequired.Should().BeTrue();

        // Dispute is flagged for admin settlement intervention
        dispute.Status.Should().Be(DisputeStatus.RequiresAdminRefundSettlement);
        dispute.AdminNotes.Should().Contain("Card expired or account closed");

        _auditLogServiceMock.Verify(a => a.LogAsync(
            "RefundSettlementFailed",
            "Transaction",
            refundTx.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            null,
            null,
            null,
            It.IsAny<CancellationToken>()), Times.Once);

        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenTransactionNotFound_ThrowsNotFoundException_AndRollsBack()
    {
        // Arrange
        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction>()).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: Guid.NewGuid(),
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "REF-123",
            FailureReason: null);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
        _txMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTransactionIsNotStudentRefund_ThrowsBadRequestException_AndRollsBack()
    {
        // Arrange
        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            Type = TransactionType.BookingPayment,
            SettlementRequired = true, Status = TransactionStatus.Pending
        };
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { tx }).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: tx.Id,
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "REF-123",
            FailureReason: null);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().ContainMatch("*Transaction is not a StudentRefund*");
        _txMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenRefundAlreadySucceeded_ThrowsConflictException_AndRollsBack()
    {
        // Arrange
        _currentUser.Set(Guid.NewGuid(), UserRole.Admin);
        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            Type = TransactionType.StudentRefund,
            Status = TransactionStatus.Succeeded
        };
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { tx }).Object);

        var command = new AdminProcessRefundCallbackCommand(
            RefundTransactionId: tx.Id,
            Outcome: TransactionStatus.Succeeded,
            ProviderReference: "REF-123",
            FailureReason: null);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Refund has already settled successfully*");
        _txMock.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenFailedRefundRetriesAndSucceeds_TransitionsLinkedDisputeOutOfRequiresAdminRefundSettlement()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);

        var dispute = new Dispute { Id = Guid.NewGuid() };
        dispute.ResolveByAdmin(adminId, DisputeResolutionDecision.StudentWinsFullRefund, "Admin resolved", DateTime.UtcNow);
        dispute.MarkRequiresAdminRefundSettlement("First attempt failed", DateTime.UtcNow);
        dispute.Status.Should().Be(DisputeStatus.RequiresAdminRefundSettlement);

        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            DisputeId = dispute.Id,
            Type = TransactionType.StudentRefund,
            Amount = 300_000m,
            Description = "Original refund description",
            SettlementRequired = true,
            Status = TransactionStatus.Failed
        };

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction> { refundTx }).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(new List<Booking>()).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(new List<OutboxMessage>()).Object);

        var result = await _handler.Handle(
            new AdminProcessRefundCallbackCommand(refundTx.Id, TransactionStatus.Succeeded, "BANK-RETRY-OK", null),
            CancellationToken.None);

        result.Status.Should().Be(TransactionStatus.Succeeded);
        result.DisputeStatus.Should().Be(DisputeStatus.Resolved.ToString());
        dispute.Status.Should().Be(DisputeStatus.Resolved);
        refundTx.Description.Should().Be("Original refund description");
    }
}
