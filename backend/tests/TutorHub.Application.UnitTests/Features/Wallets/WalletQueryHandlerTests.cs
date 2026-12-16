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
using TutorHub.Application.Features.Wallets.GetMyWallet;
using TutorHub.Application.Features.Wallets.GetWalletStatement;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Wallets;

public class WalletQueryHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();

    public WalletQueryHandlerTests()
    {
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile>()).Object);
    }

    [Fact]
    public async Task GetMyWallet_IncludesBothPendingAndProcessingInPendingWithdrawals()
    {
        // Arrange
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutor = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = user.Id
        };

        var now = DateTime.UtcNow;
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TutorProfileId = tutor.Id,
            UpdatedAt = now
        };
        wallet.CreditPending(1_000_000m, now);
        wallet.CreditAvailable(800_000m, now);
        wallet.HoldForWithdrawal(300_000m, now);

        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet> { wallet }).Object);

        _currentUser.Set(user.Id, UserRole.Tutor);
        var handler = new GetMyWalletQueryHandler(_contextMock.Object, _currentUser);

        // Act
        var result = await handler.Handle(new GetMyWalletQuery(), CancellationToken.None);

        // Assert
        result.PendingBalance.Should().Be(1_000_000m);
        result.AvailableBalance.Should().Be(500_000m);
        result.WithdrawableBalance.Should().Be(500_000m);
        result.PendingWithdrawal.Should().Be(300_000m);
        result.TotalBalance.Should().Be(1_800_000m);    // 1M + 500k + 300k
    }

    [Fact]
    public async Task GetMyWallet_WhenWalletMissing_ReturnsZeroWithoutCreatingRow()
    {
        // Arrange
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutor = new TutorProfile { Id = Guid.NewGuid(), UserId = user.Id };
        var wallets = new List<Wallet>();

        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(wallets).Object);
        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal>()).Object);

        _currentUser.Set(user.Id, UserRole.Tutor);
        var handler = new GetMyWalletQueryHandler(_contextMock.Object, _currentUser);

        // Act
        var result = await handler.Handle(new GetMyWalletQuery(), CancellationToken.None);

        // Assert: read path must not create a wallet.
        wallets.Should().BeEmpty();
        result.PendingBalance.Should().Be(0m);
        result.AvailableBalance.Should().Be(0m);
        result.WithdrawableBalance.Should().Be(0m);
        result.TotalBalance.Should().Be(0m);
    }

    [Fact]
    public async Task GetWalletStatement_ReturnsPagedTransactions()
    {
        // Arrange
        var user = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutor = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = user.Id
        };

        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TutorProfileId = tutor.Id
        };

        var transactions = new List<WalletTransaction>
        {
            new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Type = WalletTransactionType.SessionPayoutCredit,
                Amount = 500_000m,
                BalanceAfter = 500_000m,
                CreatedAt = DateTime.UtcNow.AddHours(-2)
            },
            new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Type = WalletTransactionType.WithdrawalDebit,
                Amount = 200_000m,
                BalanceAfter = 300_000m,
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            }
        };

        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet> { wallet }).Object);
        _contextMock.Setup(c => c.WalletTransactions).Returns(MockDbSetHelper.CreateMockDbSet(transactions).Object);

        _currentUser.Set(user.Id, UserRole.Tutor);
        var handler = new GetWalletStatementQueryHandler(_contextMock.Object, _currentUser);

        // Act
        var result = await handler.Handle(new GetWalletStatementQuery(), CancellationToken.None);

        // Assert
        result.Items.Should().HaveCount(2);
        result.TotalCount.Should().Be(2);
    }
}