using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.Persistence;

public class AppDbContextAppendOnlyTests
{
    [Fact]
    public async Task SaveChangesAsync_VerifiedGatewaySuccessAfterRejection_AllowsStatusCorrection()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options);
        var topUp = NewTopUp($"TOPUP{Guid.NewGuid():N}");
        topUp.RejectViaGateway("Failed callback", DateTime.UtcNow);
        context.TopUpRequests.Add(topUp);
        await context.SaveChangesAsync();

        topUp.ConfirmViaGateway("987654321", DateTime.UtcNow.AddMinutes(1));
        await context.SaveChangesAsync();

        var persisted = await context.TopUpRequests.AsNoTracking().SingleAsync();
        persisted.Status.Should().Be(TopUpRequestStatus.Confirmed);
        persisted.RejectionReason.Should().BeNull();
    }

    [Fact]
    public async Task SaveChangesAsync_VerifiedGatewaySuccessAfterRejection_AllowsCorrectionRegardlessOfAdminNoteWording()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options);
        var topUp = NewTopUp($"TOPUP{Guid.NewGuid():N}");
        topUp.RejectViaGateway("Failed callback", DateTime.UtcNow);
        // Simulate a customized/localized gateway note to prove integrity does not depend on literal AdminNote string matching.
        topUp.AdminNote = "VNPay callback failed (code 24)";
        context.TopUpRequests.Add(topUp);
        await context.SaveChangesAsync();

        topUp.ConfirmViaGateway("987654321", DateTime.UtcNow.AddMinutes(1));
        await context.SaveChangesAsync();

        var persisted = await context.TopUpRequests.AsNoTracking().SingleAsync();
        persisted.Status.Should().Be(TopUpRequestStatus.Confirmed);
        persisted.RejectionReason.Should().BeNull();
    }

    [Fact]
    public async Task SaveChangesAsync_ManualRejectionCannotBeReopenedThroughGatewayMethodOrPersistence()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options);
        var topUp = NewTopUp($"TOPUP{Guid.NewGuid():N}");
        topUp.Reject(Guid.NewGuid(), "Manually rejected", DateTime.UtcNow);
        context.TopUpRequests.Add(topUp);
        await context.SaveChangesAsync();

        // Domain boundary blocks reopening manual admin rejection
        var domainCall = () => topUp.ConfirmViaGateway("987654321", DateTime.UtcNow.AddMinutes(1));
        domainCall.Should().Throw<InvalidOperationException>()
            .WithMessage("*manually rejected by an administrator*");

        // Defense-in-depth persistence guard also blocks direct EF mutation of a manually rejected record
        context.Entry(topUp).Property(nameof(TopUpRequest.Status)).CurrentValue = TopUpRequestStatus.Confirmed;
        topUp.ProcessedByAdminId = null;
        topUp.RejectionReason = null;
        var save = () => context.SaveChangesAsync();
        await save.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Settled TopUpRequest records are immutable*");
    }

    [Fact]
    public async Task SaveChangesAsync_GatewayStatusCorrectionCannotChangeOriginalAmount()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options);
        var topUp = NewTopUp($"TOPUP{Guid.NewGuid():N}");
        topUp.RejectViaGateway("Failed callback", DateTime.UtcNow);
        context.TopUpRequests.Add(topUp);
        await context.SaveChangesAsync();

        topUp.ConfirmViaGateway("987654321", DateTime.UtcNow.AddMinutes(1));
        topUp.Amount = 1m;
        var save = () => context.SaveChangesAsync();
        await save.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Settled TopUpRequest records are immutable*");
    }

    private static TopUpRequest NewTopUp(string reference) => new()
    {
        Id = Guid.NewGuid(),
        WalletId = Guid.NewGuid(),
        Amount = 150_000m,
        TransferReference = reference,
        RequestedAt = DateTime.UtcNow
    };

    [Fact]
    public async Task SaveChangesAsync_WhenModifyingTransaction_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.SessionPayoutCredit,
            Amount = 100_000m,
            Status = TransactionStatus.Released,
            CreatedAt = DateTime.UtcNow
        };

        context.Transactions.Add(tx);
        await context.SaveChangesAsync();

        // Act: Attempt to modify settled transaction to Refunded
        tx.Status = TransactionStatus.Refunded;

        // Assert: Throws InvalidOperationException per integrity rules
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*immutable*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenDeletingTransaction_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.BookingPayment,
            Amount = 100_000m,
            Status = TransactionStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        context.Transactions.Add(tx);
        await context.SaveChangesAsync();

        // Act: Attempt to delete existing transaction
        context.Transactions.Remove(tx);

        // Assert: Throws InvalidOperationException per integrity rules
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*cannot be deleted*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenModifyingAuditLog_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var log = new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = "DisputeResolved",
            EntityName = "Dispute",
            EntityId = Guid.NewGuid().ToString(),
            CorrelationId = "corr-123",
            CreatedAt = DateTime.UtcNow
        };

        context.AuditLogs.Add(log);
        await context.SaveChangesAsync();

        // Act: Attempt to tamper with audit log
        log.Action = "TamperedAction";

        // Assert: Throws InvalidOperationException per integrity rules
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*AuditLog records are append-only*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenDeletingAuditLog_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var log = new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = "PlatformFeeUpdated",
            EntityName = "PlatformSetting",
            EntityId = "PlatformFeeRate",
            CorrelationId = "corr-456",
            CreatedAt = DateTime.UtcNow
        };

        context.AuditLogs.Add(log);
        await context.SaveChangesAsync();

        // Act: Attempt to delete audit log
        context.AuditLogs.Remove(log);

        // Assert: Throws InvalidOperationException per integrity rules
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*AuditLog records are append-only*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenAdjustmentPointsToNonEarningTransaction_ThrowsInvalidOperationException()
    {
        // Arrange (Anti-Chaining Test: Domain factory + zero-I/O in-memory ChangeTracker defense)
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var firstAdjustment = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.StudentRefund,
            Amount = 100_000m,
            Status = TransactionStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        context.Transactions.Add(firstAdjustment);
        await context.SaveChangesAsync();

        // Domain boundary rejects chaining immediately without touching DB
        var domainCreate = () => Transaction.CreateFeeReversal(
            firstAdjustment.BookingId,
            null,
            null,
            firstAdjustment,
            0.10m,
            10_000m,
            "CHAIN-TEST",
            DateTime.UtcNow);
        domainCreate.Should().Throw<ArgumentException>()
            .WithMessage("*original payout transaction*");

        // Defense-in-depth in-memory ChangeTracker guard blocks EF bypass with zero sync DB queries
        var chainedAdjustment = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = firstAdjustment.BookingId,
            Type = TransactionType.PlatformFeeReversal,
            Amount = 0m,
            PlatformFeeAmount = 10_000m,
            Status = TransactionStatus.Succeeded,
            CreatedAt = DateTime.UtcNow
        };
        context.Transactions.Add(chainedAdjustment);
        context.Entry(chainedAdjustment).Property(nameof(Transaction.RelatedTransactionId)).CurrentValue = firstAdjustment.Id;

        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*chaining is forbidden*");
    }

    [Fact]
    public async Task SaveChangesAsync_WalletLedgerDomainMethod_PersistsAsAddedWithoutTriggeringAppendOnlyGuard()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        await using var context = new AppDbContext(options);
        var now = DateTime.UtcNow;
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), CreatedAt = now, UpdatedAt = now };
        context.Wallets.Add(wallet);
        await context.SaveChangesAsync();

        var entry = wallet.CreditAvailable(
            150_000m,
            now.AddMinutes(1),
            new WalletLedgerEntry(WalletTransactionType.TopUpCredit, ReferenceType: "TopUpRequest", ReferenceId: Guid.NewGuid(), Description: "Top-up"));
        context.WalletTransactions.Add(entry);
        await context.SaveChangesAsync();

        var persisted = await context.WalletTransactions.AsNoTracking().SingleAsync(t => t.Id == entry.Id);
        persisted.BalanceBefore.Should().Be(0m);
        persisted.BalanceAfter.Should().Be(150_000m);
        persisted.BalanceBucket.Should().Be(WalletBalanceBucket.Available);
    }

    /// <summary>Every public persistence entry point on DbContext.</summary>
    public enum SaveEntryPoint
    {
        SaveChanges,
        SaveChangesWithAcceptAllChanges,
        SaveChangesAsync,
        SaveChangesAsyncWithAcceptAllChanges
    }

    private static Task InvokeSave(AppDbContext context, SaveEntryPoint entryPoint) => entryPoint switch
    {
        SaveEntryPoint.SaveChanges => Task.FromResult(context.SaveChanges()),
        SaveEntryPoint.SaveChangesWithAcceptAllChanges =>
            Task.FromResult(context.SaveChanges(acceptAllChangesOnSuccess: true)),
        SaveEntryPoint.SaveChangesAsync => context.SaveChangesAsync(),
        SaveEntryPoint.SaveChangesAsyncWithAcceptAllChanges =>
            context.SaveChangesAsync(acceptAllChangesOnSuccess: true),
        _ => throw new ArgumentOutOfRangeException(nameof(entryPoint))
    };

    [Theory]
    [InlineData(SaveEntryPoint.SaveChanges)]
    [InlineData(SaveEntryPoint.SaveChangesWithAcceptAllChanges)]
    [InlineData(SaveEntryPoint.SaveChangesAsync)]
    [InlineData(SaveEntryPoint.SaveChangesAsyncWithAcceptAllChanges)]
    public async Task EverySaveEntryPoint_BlocksModifyingSettledTransaction(SaveEntryPoint entryPoint)
    {
        // guarding only the async overload left three doors open.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            Type = TransactionType.SessionPayoutCredit,
            Amount = 100_000m,
            Status = TransactionStatus.Released,
            CreatedAt = DateTime.UtcNow
        };
        context.Transactions.Add(tx);
        await context.SaveChangesAsync();

        tx.Status = TransactionStatus.Refunded;

        Func<Task> act = async () => await InvokeSave(context, entryPoint);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*immutable*");
    }

    [Theory]
    [InlineData(SaveEntryPoint.SaveChanges)]
    [InlineData(SaveEntryPoint.SaveChangesWithAcceptAllChanges)]
    [InlineData(SaveEntryPoint.SaveChangesAsync)]
    [InlineData(SaveEntryPoint.SaveChangesAsyncWithAcceptAllChanges)]
    public async Task EverySaveEntryPoint_BlocksDeletingAuditLog(SaveEntryPoint entryPoint)
    {
        // Guarding ledger immutability on every overload.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var log = new AuditLog
        {
            Id = Guid.NewGuid(),
            Action = "PlatformFeeRateUpdated",
            EntityName = "PlatformSetting",
            EntityId = "PlatformFeeRate",
            CorrelationId = "corr-guard",
            CreatedAt = DateTime.UtcNow
        };
        context.AuditLogs.Add(log);
        await context.SaveChangesAsync();

        context.AuditLogs.Remove(log);

        Func<Task> act = async () => await InvokeSave(context, entryPoint);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*AuditLog records are append-only*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenModifyingStudentWalletTransaction_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var tx = new StudentWalletTransaction
        {
            Id = Guid.NewGuid(),
            StudentWalletId = Guid.NewGuid(),
            Type = StudentWalletTransactionType.TopUpCredit,
            Direction = FinancialDirection.Credit,
            Amount = 100_000m,
            BalanceBefore = 0m,
            BalanceAfter = 100_000m,
            ReferenceType = "TopUpRequest",
            ReferenceId = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow
        };

        context.WalletTransactions.Add(tx);
        await context.SaveChangesAsync();

        // Act: Attempt to modify immutable student ledger entry
        tx.Amount = 200_000m;

        // Assert
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*StudentWalletTransaction records are append-only and cannot be modified or deleted*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenDeletingStudentWalletTransaction_ThrowsInvalidOperationException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var context = new AppDbContext(options);

        var tx = new StudentWalletTransaction
        {
            Id = Guid.NewGuid(),
            StudentWalletId = Guid.NewGuid(),
            Type = StudentWalletTransactionType.TopUpCredit,
            Direction = FinancialDirection.Credit,
            Amount = 100_000m,
            BalanceBefore = 0m,
            BalanceAfter = 100_000m,
            ReferenceType = "TopUpRequest",
            ReferenceId = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow
        };

        context.WalletTransactions.Add(tx);
        await context.SaveChangesAsync();

        // Act: Attempt to delete ledger record
        context.WalletTransactions.Remove(tx);

        // Assert
        var act = () => context.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*StudentWalletTransaction records are append-only and cannot be modified or deleted*");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenModifyingOrDeletingDisputeResponse_ThrowsInvalidOperationException()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        await using var context = new AppDbContext(options);

        var response = new DisputeResponse
        {
            Id = Guid.NewGuid(),
            DisputeId = Guid.NewGuid(),
            AuthorUserId = Guid.NewGuid(),
            Content = "Initial immutable explanation.",
            CreatedAt = DateTime.UtcNow
        };
        context.DisputeResponses.Add(response);
        await context.SaveChangesAsync();

        context.Entry(response).Property(nameof(DisputeResponse.Content)).CurrentValue = "Tampered explanation.";
        var modifyAct = () => context.SaveChangesAsync();
        await modifyAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*DisputeResponse records are append-only*");

        context.Entry(response).State = EntityState.Unchanged;
        context.DisputeResponses.Remove(response);
        var deleteAct = () => context.SaveChangesAsync();
        await deleteAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*DisputeResponse records are append-only*");
    }
}

