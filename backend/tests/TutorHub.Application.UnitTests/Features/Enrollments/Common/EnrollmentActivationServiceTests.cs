using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Enrollments.Common;

/// <summary>
/// The enrollment platform-fee snapshot must come from the
/// configured PlatformFeeOptions and must NEVER fall back to a guessed rate.
/// Approved tutors must already have a wallet provisioned before activation.
/// </summary>
public class EnrollmentActivationServiceTests
{
    private static readonly DateTime Now = new(2030, 2, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly List<Wallet> _wallets = new();
    private readonly List<WalletTransaction> _walletTransactions = new();

    public EnrollmentActivationServiceTests()
    {
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(_wallets).Object);
        _contextMock.Setup(c => c.WalletTransactions).Returns(MockDbSetHelper.CreateMockDbSet(_walletTransactions).Object);
        _contextMock.Setup(c => c.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(new List<Enrollment>()).Object);
    }

    private static IOptions<PlatformFeeOptions> CreateOptions(decimal? feeRate) =>
        Microsoft.Extensions.Options.Options.Create(new PlatformFeeOptions { Rate = feeRate });

    private Booking CreateBookingWithTutorWallet(decimal totalPrice = 300_000m, int totalSessions = 3, bool seedWallet = true)
    {
        var booking = new BookingBuilder()
            .WithServiceId(Guid.NewGuid())
            .WithSnapshot(totalPrice, totalSessions)
            .Build();

        if (seedWallet)
        {
            _wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = booking.TutorProfile.UserId,
                TutorProfileId = booking.TutorProfileId,
                CreatedAt = Now,
                UpdatedAt = Now
            });
        }

        return booking;
    }

    [Fact]
    public async Task ActivateAsync_WhenPlatformFeeSettingIsMissing_ThrowsInsteadOfGuessing()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(null));
        var act = () => sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, cancellationToken: CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*PlatformFee:Rate*missing*");
    }

    [Theory]
    [InlineData(1.5)]       // >= 1 (100%+)
    [InlineData(-0.1)]      // negative
    [InlineData(0.12345)]   // exceeds numeric(5,4) scale
    public async Task ActivateAsync_WhenPlatformFeeValueIsInvalid_Throws(double settingValue)
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions((decimal)settingValue));

        var act = () => sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, cancellationToken: CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*PlatformFee:Rate*invalid*");
    }

    [Fact]
    public async Task ActivateAsync_SnapshotsConfiguredRateExactly_NotTheFormerTenPercentDefault()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.12m));

        var enrollment = await sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, cancellationToken: CancellationToken.None);

        enrollment.PlatformFeeRate.Should().Be(0.12m);
    }

    [Fact]
    public async Task ActivateAsync_WhenConfiguredRateIsZero_KeepsZero()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0m));

        var enrollment = await sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, cancellationToken: CancellationToken.None);

        enrollment.PlatformFeeRate.Should().Be(0m);
    }

    [Fact]
    public async Task ActivateAsync_WhenTutorWalletMissing_ThrowsWithoutLazyCreating()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(seedWallet: false);

        var act = () => sut.ActivateAsync(booking, Now, cancellationToken: CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Tutor wallet not found*");
        _wallets.Should().BeEmpty();
    }

    [Fact]
    public async Task ActivateAsync_AllocatesSessionsEscrowsGrossAmountAndRecordsPendingLedgerEntry()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.12m));

        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3);

        var enrollment = await sut.ActivateAsync(booking, Now, cancellationToken: CancellationToken.None);

        enrollment.Sessions.Should().HaveCount(3);
        enrollment.Sessions.Sum(s => s.SessionPrice).Should().Be(300_000m);
        _wallets.Should().ContainSingle();
        _wallets[0].PendingBalance.Should().Be(300_000m);
        _walletTransactions.Should().ContainSingle(wt =>
            wt.WalletId == _wallets[0].Id
            && wt.Type == WalletTransactionType.EscrowHoldCredit
            && wt.Direction == FinancialDirection.Credit
            && wt.BalanceBucket == WalletBalanceBucket.Pending
            && wt.BalanceBefore == 0m
            && wt.BalanceAfter == 300_000m
            && wt.Amount == 300_000m
            && wt.ReferenceId == enrollment.Id);
    }

    [Fact]
    public async Task ActivateAsync_WithExplicitLockedTutorWallet_ReusesWalletWithoutQueryingWalletsDbSet()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var lockedTutorWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = booking.TutorProfile.UserId,
            TutorProfileId = booking.TutorProfileId,
            CreatedAt = Now,
            UpdatedAt = Now
        };
        _contextMock.Setup(c => c.Wallets).Throws(new InvalidOperationException("Should not query Wallets when locked wallet is supplied."));

        var enrollment = await sut.ActivateAsync(booking, Now, lockedTutorWallet, CancellationToken.None);

        enrollment.Sessions.Should().HaveCount(3);
        lockedTutorWallet.PendingBalance.Should().Be(300_000m);
        _walletTransactions.Should().ContainSingle(wt => wt.WalletId == lockedTutorWallet.Id && wt.Amount == 300_000m);
    }

    [Fact]
    public async Task ActivateAsync_WithLockedWalletBelongingToAnotherUser_ThrowsInvalidOperationException()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var wrongWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            CreatedAt = Now,
            UpdatedAt = Now
        };

        var act = () => sut.ActivateAsync(booking, Now, wrongWallet, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to TutorProfile*");
    }

    [Fact]
    public async Task ActivateAsync_WithLockedWalletHavingMismatchedTutorProfileId_ThrowsInvalidOperationException()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var mismatchedProfileWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = booking.TutorProfile.UserId,
            TutorProfileId = Guid.NewGuid(),
            CreatedAt = Now,
            UpdatedAt = Now
        };

        var act = () => sut.ActivateAsync(booking, Now, mismatchedProfileWallet, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to TutorProfile*");
        mismatchedProfileWallet.TutorProfileId.Should().NotBe(booking.TutorProfileId);
        mismatchedProfileWallet.PendingBalance.Should().Be(0m);
        _walletTransactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ActivateAsync_WhenSelfLockingWalletWithMismatchedTutorProfileId_ThrowsWithoutOverwritingLink()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var otherProfileId = Guid.NewGuid();
        var mismatchedWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = booking.TutorProfile.UserId,
            TutorProfileId = otherProfileId,
            CreatedAt = Now,
            UpdatedAt = Now
        };
        _wallets.Add(mismatchedWallet);

        var act = () => sut.ActivateAsync(booking, Now, lockedTutorWallet: null, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to TutorProfile*");
        mismatchedWallet.TutorProfileId.Should().Be(otherProfileId);
        mismatchedWallet.PendingBalance.Should().Be(0m);
        _walletTransactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ActivateAsync_WithLegacyLockedWalletMissingTutorProfileId_LinksProfileAndCreditsEscrow()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var legacyWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = booking.TutorProfile.UserId,
            TutorProfileId = null,
            CreatedAt = Now,
            UpdatedAt = Now
        };

        var enrollment = await sut.ActivateAsync(booking, Now, legacyWallet, CancellationToken.None);

        enrollment.Status.Should().Be(EnrollmentStatus.Active);
        legacyWallet.TutorProfileId.Should().Be(booking.TutorProfileId);
        legacyWallet.PendingBalance.Should().Be(300_000m);
        _walletTransactions.Should().ContainSingle(wt => wt.WalletId == legacyWallet.Id && wt.Amount == 300_000m);
    }

    [Fact]
    public async Task ActivateAsync_WithDetachedLockedWalletOnRealDbContext_ThrowsInvalidOperationException()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"activation_detached_{Guid.NewGuid():N}")
            .Options;
        await using var realCtx = new AppDbContext(opts);
        var sut = new EnrollmentActivationService(realCtx, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3, seedWallet: false);
        var detachedWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = booking.TutorProfile.UserId,
            TutorProfileId = booking.TutorProfileId,
            CreatedAt = Now,
            UpdatedAt = Now
        };

        var act = () => sut.ActivateAsync(booking, Now, detachedWallet, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*must be tracked by the current DbContext*");
    }

    [Fact]
    public async Task ActivateAsync_WhenWalletTransactionsAddThrows_PropagatesFailureInsteadOfSkippingLedger()
    {
        var failingLedgerSet = new Mock<DbSet<WalletTransaction>>();
        failingLedgerSet
            .Setup(s => s.Add(It.IsAny<WalletTransaction>()))
            .Throws(new InvalidOperationException("Simulated ledger DbSet write failure."));
        _contextMock.Setup(c => c.WalletTransactions).Returns(failingLedgerSet.Object);

        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3);

        var act = () => sut.ActivateAsync(booking, Now, cancellationToken: CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Simulated ledger DbSet write failure.");
    }
}
