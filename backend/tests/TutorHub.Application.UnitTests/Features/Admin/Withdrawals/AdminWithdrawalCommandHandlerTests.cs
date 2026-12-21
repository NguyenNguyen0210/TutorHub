using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawalById;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Admin.Withdrawals;

public class AdminWithdrawalCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IAuditLogService> _auditLogServiceMock = new();
    private readonly StubCurrentUserService _currentUser = new();

    private static (Withdrawal withdrawal, Wallet wallet, User adminUser) CreateTestAggregate(WithdrawalStatus initialStatus = WithdrawalStatus.Pending)
    {
        var adminUser = new UserBuilder().WithRole(UserRole.Admin).Build();
        var tutorUser = new UserBuilder().WithRole(UserRole.Tutor).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var now = DateTime.UtcNow;
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            UpdatedAt = now
        };
        wallet.CreditAvailable(500_000m, now);

        var withdrawal = new Withdrawal
        {
            Id = Guid.NewGuid(),
            WalletId = wallet.Id,
            Wallet = wallet,
            Amount = 300_000m,
            BankName = "Vietcombank",
            BankCode = "VCB",
            AccountNumber = "0123456789",
            AccountHolderName = "NGUYEN VAN A",
            RequestedAt = now.AddHours(-1)
        };

        if (initialStatus == WithdrawalStatus.Processing)
        {
            withdrawal.MarkProcessing(adminUser.Id, now);
        }
        else if (initialStatus == WithdrawalStatus.Completed)
        {
            withdrawal.MarkProcessing(adminUser.Id, now);
            withdrawal.Complete(adminUser.Id, now);
        }
        else if (initialStatus == WithdrawalStatus.Failed)
        {
            withdrawal.MarkProcessing(adminUser.Id, now);
            withdrawal.Fail("Test setup failure", adminUser.Id, now);
        }

        return (withdrawal, wallet, adminUser);
    }

    [Fact]
    public async Task ProcessWithdrawal_FromNonPending_ThrowsConflictException()
    {
        // Arrange
        var (withdrawal, wallet, admin) = CreateTestAggregate(WithdrawalStatus.Processing);

        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal> { withdrawal }).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { admin }).Object);

        _currentUser.Set(admin.Id, UserRole.Admin);
        var handler = new ProcessWithdrawalCommandHandler(_contextMock.Object, _auditLogServiceMock.Object, _currentUser, StubClock.Instance);
        var command = new ProcessWithdrawalCommand(withdrawal.Id);

        // Act
        var act = () => handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Must be in Pending status*");
    }

    [Fact]
    public async Task ProcessWithdrawal_WhenStatusConcurrencyTokenConflicts_ThrowsConflictException()
    {
        var (withdrawal, _, admin) = CreateTestAggregate(WithdrawalStatus.Pending);

        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal> { withdrawal }).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { admin }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("Concurrent claim"));

        _currentUser.Set(admin.Id, UserRole.Admin);
        var handler = new ProcessWithdrawalCommandHandler(_contextMock.Object, _auditLogServiceMock.Object, _currentUser, StubClock.Instance);

        var act = () => handler.Handle(new ProcessWithdrawalCommand(withdrawal.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task CompleteWithdrawal_FromPending_ThrowsConflictException()
    {
        // Arrange (Strict State Machine Guard)
        var (withdrawal, wallet, admin) = CreateTestAggregate(WithdrawalStatus.Pending);

        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal> { withdrawal }).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { admin }).Object);

        _currentUser.Set(admin.Id, UserRole.Admin);
        var handler = new CompleteWithdrawalCommandHandler(new RecordingEmailSender().CreateService(_contextMock.Object), _contextMock.Object, _auditLogServiceMock.Object, _currentUser, StubClock.Instance, NoOpTransactionLock.Instance);
        var command = new CompleteWithdrawalCommand(withdrawal.Id);

        // Act
        var act = () => handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Must be in Processing status*");
    }

    [Fact]
    public async Task FailWithdrawal_FromPending_ThrowsConflictException()
    {
        // Arrange (Strict State Machine Guard)
        var (withdrawal, wallet, admin) = CreateTestAggregate(WithdrawalStatus.Pending);

        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal> { withdrawal }).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { admin }).Object);

        _currentUser.Set(admin.Id, UserRole.Admin);
        var handler = new FailWithdrawalCommandHandler(new RecordingEmailSender().CreateService(_contextMock.Object), _contextMock.Object, StubClock.Instance, _auditLogServiceMock.Object, _currentUser, NoOpTransactionLock.Instance);
        var command = new FailWithdrawalCommand(withdrawal.Id, "Reason");

        // Act
        var act = () => handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.Errors.Should().ContainMatch("*Must be in Processing status*");
    }

    [Fact]
    public async Task GetAdminWithdrawalById_ExistingId_ReturnsDto()
    {
        // Arrange
        var (withdrawal, wallet, admin) = CreateTestAggregate(WithdrawalStatus.Pending);

        _contextMock.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal> { withdrawal }).Object);
        _contextMock.Setup(c => c.WalletTransactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<WalletTransaction>()).Object);
        _contextMock.Setup(c => c.AuditLogs).Returns(MockDbSetHelper.CreateMockDbSet(new List<AuditLog>()).Object);

        var handler = new GetAdminWithdrawalByIdQueryHandler(_contextMock.Object);

        // Act
        var result = await handler.Handle(new GetAdminWithdrawalByIdQuery(withdrawal.Id), CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(withdrawal.Id);
        result.Amount.Should().Be(300_000m);
    }
}

