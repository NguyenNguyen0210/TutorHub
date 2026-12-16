using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Options;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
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
    private readonly List<OutboxMessage> _outbox = new();

    public EnrollmentActivationServiceTests()
    {
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(_wallets).Object);
        _contextMock.Setup(c => c.WalletTransactions).Returns(MockDbSetHelper.CreateMockDbSet(_walletTransactions).Object);
        _contextMock.Setup(c => c.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(new List<Enrollment>()).Object);
        _contextMock.Setup(c => c.OutboxMessages).Returns(MockDbSetHelper.CreateMockDbSet(_outbox).Object);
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
        var act = () => sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, CancellationToken.None);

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

        var act = () => sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*PlatformFee:Rate*invalid*");
    }

    [Fact]
    public async Task ActivateAsync_SnapshotsConfiguredRateExactly_NotTheFormerTenPercentDefault()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.12m));

        var enrollment = await sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, CancellationToken.None);

        enrollment.PlatformFeeRate.Should().Be(0.12m);
    }

    [Fact]
    public async Task ActivateAsync_WhenConfiguredRateIsZero_KeepsZero()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0m));

        var enrollment = await sut.ActivateAsync(CreateBookingWithTutorWallet(), Now, CancellationToken.None);

        enrollment.PlatformFeeRate.Should().Be(0m);
    }

    [Fact]
    public async Task ActivateAsync_WhenTutorWalletMissing_ThrowsWithoutLazyCreating()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.10m));
        var booking = CreateBookingWithTutorWallet(seedWallet: false);

        var act = () => sut.ActivateAsync(booking, Now, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Tutor wallet not found*");
        _wallets.Should().BeEmpty();
    }

    [Fact]
    public async Task ActivateAsync_AllocatesSessionsEscrowsGrossAmountAndRecordsPendingLedgerEntry()
    {
        var sut = new EnrollmentActivationService(_contextMock.Object, CreateOptions(0.12m));

        var booking = CreateBookingWithTutorWallet(totalPrice: 300_000m, totalSessions: 3);

        var enrollment = await sut.ActivateAsync(booking, Now, CancellationToken.None);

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
}
