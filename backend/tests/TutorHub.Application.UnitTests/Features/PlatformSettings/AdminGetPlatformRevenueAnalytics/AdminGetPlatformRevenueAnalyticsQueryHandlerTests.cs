using FluentAssertions;
using Moq;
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
using TutorHub.Application.Features.PlatformSettings.AdminGetPlatformRevenueAnalytics;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.PlatformSettings.AdminGetPlatformRevenueAnalytics;

public class AdminGetPlatformRevenueAnalyticsQueryHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly AdminGetPlatformRevenueAnalyticsQueryHandler _handler;

    public AdminGetPlatformRevenueAnalyticsQueryHandlerTests()
    {
        _handler = new AdminGetPlatformRevenueAnalyticsQueryHandler(_contextMock.Object);
    }

    [Fact]
    public async Task Handle_CountsPaidBookingEscrow_WithoutCountingPendingOrFailedPayments()
    {
        var transactions = new List<Transaction> {
            new() { Type = TransactionType.BookingPayment, Status = TransactionStatus.Held, Amount = 900_000m },
            new() { Type = TransactionType.BookingPayment, Status = TransactionStatus.Pending, Amount = 5_000_000m },
            new() { Type = TransactionType.BookingPayment, Status = TransactionStatus.Failed, Amount = 7_000_000m }
        };
        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session>()).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);
        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);
        result.GrossBookingVolume.Should().Be(900_000m);
        result.RecognizedPlatformFee.Should().Be(0m);
    }

    [Fact]
    public async Task Handle_ReconcilesNetPlatformRevenueWithReversals()
    {
        // Arrange
        // Released session earning: Gross 1,000,000; Commission 100,000
        var earningTx = new Transaction
        {
            Id = Guid.NewGuid(),
            Type = TransactionType.SessionPayoutCredit,
            Amount = 1_000_000m,
            PlatformFeeAmount = 100_000m,
            PayoutAmount = 900_000m,
            Status = TransactionStatus.Released
        };

        // Platform fee reversal from dispute: 40,000
        var reversalTx = new Transaction
        {
            Id = Guid.NewGuid(),
            Type = TransactionType.PlatformFeeReversal,
            Amount = 0m,
            PlatformFeeAmount = 40_000m,
            Status = TransactionStatus.Succeeded
        };

        // Student refund from dispute: 400,000 (Succeeded + linked to Dispute)
        var disputeId = Guid.NewGuid();
        var refundTx = new Transaction
        {
            Id = Guid.NewGuid(),
            DisputeId = disputeId,
            Type = TransactionType.StudentRefund,
            Amount = 400_000m,
            Status = TransactionStatus.Succeeded
        };

        var transactions = new List<Transaction> { earningTx, reversalTx, refundTx };
        var sessions = new List<Session>();
        var disputes = new List<Dispute>
        {
            new() { Id = disputeId } // dummy dispute
        };

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(sessions).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);

        // Act
        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.RecognizedPlatformFee.Should().Be(100_000m);
        result.PlatformFeeReversals.Should().Be(40_000m);
        result.NetRecognizedPlatformRevenue.Should().Be(60_000m); // 100k - 40k = 60k
        result.DisputeMetrics.TotalRefundedToStudents.Should().Be(400_000m);
        result.DisputeMetrics.TotalFeeReversed.Should().Be(40_000m);
    }

    [Fact]
    public async Task Handle_ExcludesUnreleasedPendingEscrowFromRecognizedRevenue()
    {
        // Arrange
        // Unreleased session in pending escrow
        var pendingSession = new Session
        {
            Id = Guid.NewGuid(),
            SessionPrice = 2_000_000m,
            Enrollment = new Enrollment { PlatformFeeRate = 0.10m }
        };

        var sessions = new List<Session> { pendingSession };
        var transactions = new List<Transaction>();
        var disputes = new List<Dispute>();

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(sessions).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);

        // Act
        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);

        // Assert
        result.RecognizedPlatformFee.Should().Be(0m);
        result.NetRecognizedPlatformRevenue.Should().Be(0m);
        result.UnrecognizedPendingPlatformFee.Should().Be(200_000m); // 2,000,000 * 0.10 in pending escrow
    }

    [Fact]
    public async Task Handle_ZeroFeeRate_DoesNotApplyFallbackFee()
    {
        // Arrange: a legitimate 0% snapshot must stay 0, never coerced to 10%.
        var pendingSession = new Session
        {
            Id = Guid.NewGuid(),
            SessionPrice = 2_000_000m,
            Enrollment = new Enrollment { PlatformFeeRate = 0m }
        };

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction>()).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session> { pendingSession }).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);

        // Act
        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);

        // Assert
        result.UnrecognizedPendingPlatformFee.Should().Be(0m);
    }

    [Fact]
    public async Task Handle_ExcludesFullRefundCompletedSessionFromUnrecognizedPendingFee()
    {
        var now = DateTime.UtcNow;
        var enrollment = new Enrollment { PlatformFeeRate = 0.10m };
        var completedRefundedSession = new Session
        {
            Id = Guid.NewGuid(),
            SessionPrice = 300_000m,
            Enrollment = enrollment,
        };
        completedRefundedSession.Schedule(now.AddDays(-1), now.AddDays(-1).AddHours(1), now.AddDays(-2));
        completedRefundedSession.Complete(now);

        var scheduledSession = new Session
        {
            Id = Guid.NewGuid(),
            SessionPrice = 200_000m,
            Enrollment = enrollment,
        };

        var sessions = new List<Session> { completedRefundedSession, scheduledSession };

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Transaction>()).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(sessions).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute>()).Object);

        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);

        result.UnrecognizedPendingPlatformFee.Should().Be(20_000m);
    }

    [Fact]
    public async Task Handle_ExcludesPendingFailedAndNonDisputeRefunds_AndCountsRequiresAdminRefundSettlementAsOpen()
    {
        var now = DateTime.UtcNow;
        var adminId = Guid.NewGuid();
        var disputeId = Guid.NewGuid();
        var transactions = new List<Transaction>
        {
            new() { Id = Guid.NewGuid(), DisputeId = disputeId, Type = TransactionType.StudentRefund, Status = TransactionStatus.Succeeded, Amount = 150_000m },
            new() { Id = Guid.NewGuid(), DisputeId = disputeId, Type = TransactionType.StudentRefund, Status = TransactionStatus.Pending, Amount = 300_000m },
            new() { Id = Guid.NewGuid(), DisputeId = disputeId, Type = TransactionType.StudentRefund, Status = TransactionStatus.Failed, Amount = 250_000m },
            new() { Id = Guid.NewGuid(), DisputeId = null, Type = TransactionType.StudentRefund, Status = TransactionStatus.Succeeded, Amount = 500_000m },
        };

        var dOpen = new Dispute { Id = Guid.NewGuid() };
        var dIntervention = new Dispute { Id = Guid.NewGuid() };
        dIntervention.MarkRequiresAdminFinancialIntervention("Needs intervention", now);
        var dRefundSettlement = new Dispute { Id = Guid.NewGuid() };
        dRefundSettlement.MarkRequiresAdminRefundSettlement("Pending refund settlement", now);
        var dUnderReview = new Dispute { Id = Guid.NewGuid() };
        dUnderReview.MoveUnderReview(adminId, now);
        var dDismissed = new Dispute { Id = Guid.NewGuid() };
        dDismissed.DismissByAdmin(adminId, "Dismissed for test", now);

        var disputes = new List<Dispute> { dOpen, dIntervention, dRefundSettlement, dUnderReview, dDismissed };

        _contextMock.Setup(c => c.Transactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);
        _contextMock.Setup(c => c.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session>()).Object);
        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(disputes).Object);

        var result = await _handler.Handle(new AdminGetPlatformRevenueAnalyticsQuery(), CancellationToken.None);

        result.DisputeMetrics.TotalRefundedToStudents.Should().Be(150_000m);
        result.DisputeMetrics.TotalDisputes.Should().Be(5);
        result.DisputeMetrics.OpenDisputes.Should().Be(3);
        result.DisputeMetrics.UnderReviewDisputes.Should().Be(1);
        result.DisputeMetrics.DismissedDisputes.Should().Be(1);
    }
}
