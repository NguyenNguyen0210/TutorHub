using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Withdrawal lifecycle & concurrency tests on real PostgreSQL — withdrawable enforcement,
/// row-level locking, concurrent Process/Complete/Fail, admin ownership, and rollback integrity.
/// </summary>
public class WithdrawalFlowTests : IntegrationTestBase
{
    public WithdrawalFlowTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<User> SeedSecondAdminAsync()
    {
        var secondAdmin = new User
        {
            Id = Guid.NewGuid(),
            Email = $"admin2.{Guid.NewGuid():N}@test.local",
            PasswordHash = SeedHelper.DemoPasswordHash,
            FullName = "Second Admin",
            Role = UserRole.Admin,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        Db.Users.Add(secondAdmin);
        await Db.SaveChangesAsync();
        return secondAdmin;
    }

    [Fact]
    public async Task CreateWithdrawal_DeductsWithdrawable_AndCreatesSingleNotification()
    {
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var result = await SendAsync(new CreateWithdrawalCommand(
            Amount: 300_000m,
            BankName: "Vietcombank",
            BankCode: "VCB",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        result.Status.Should().Be(WithdrawalStatus.Pending);

        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.Id == result.WalletId);
        wallet.AvailableBalance.Should().Be(700_000m);

        var ledger = await Db.WalletTransactions
            .AsNoTracking()
            .Where(t => t.WithdrawalId == result.Id)
            .ToListAsync();
        ledger.Should().ContainSingle()
            .Which.Type.Should().Be(WalletTransactionType.WithdrawalDebit);

        (await Db.Notifications.CountAsync(n => n.UserId == tutorUser.Id && n.Type == "WithdrawalRequested"
            && n.DeepLink == $"/tutor/wallet?tab=withdrawals&recordId={result.Id}")).Should().Be(1);
    }

    [Fact]
    public async Task CreateWithdrawal_WhenAmountExceedsWithdrawable_Throws()
    {
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(
            Db, availableBalance: 100_000m);

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var act = () => SendAsync(new CreateWithdrawalCommand(
            Amount: 300_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task FullLifecycle_Pending_To_Processing_To_Completed()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        var processing = await SendAsync(new ProcessWithdrawalCommand(created.Id));
        var completed = await SendAsync(new CompleteWithdrawalCommand(created.Id, "FT20261215-001"));

        processing.Status.Should().Be(WithdrawalStatus.Processing);
        completed.Status.Should().Be(WithdrawalStatus.Completed);
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.Id == created.WalletId);
        wallet.AvailableBalance.Should().Be(800_000m);
        wallet.WithdrawingBalance.Should().Be(0m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement))
            .Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentCompletion_SettlesWithdrawalOnlyOnce()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(created.Id));

        var first = SendAsync(new CompleteWithdrawalCommand(created.Id, "FT-CONCURRENT-1"));
        var second = SendAsync(new CompleteWithdrawalCommand(created.Id, "FT-CONCURRENT-2"));
        var act = () => Task.WhenAll(first, second);
        await act.Should().ThrowAsync<ConflictException>();

        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.WithdrawingBalance.Should().Be(0m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement))
            .Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentProcess_ByTwoAdmins_OnlyOneClaimsWithdrawal()
    {
        var (tutorUser, _, adminA) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var adminB = await SeedSecondAdminAsync();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        async Task<bool> TryProcessAsAsync(Guid adminId)
        {
            using var scope = scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var actor = new TestCurrentUserService();
            actor.Set(adminId, UserRole.Admin);
            var handler = new ProcessWithdrawalCommandHandler(
                sp.GetRequiredService<IAppDbContext>(),
                sp.GetRequiredService<IAuditLogService>(),
                actor,
                sp.GetRequiredService<IClock>());
            try
            {
                await handler.Handle(new ProcessWithdrawalCommand(created.Id), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(TryProcessAsAsync(adminA.Id), TryProcessAsAsync(adminB.Id));
        results.Count(x => x).Should().Be(1);

        var fresh = await Db.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        fresh.Status.Should().Be(WithdrawalStatus.Processing);
        fresh.ProcessingStartedByAdminId.Should().NotBeNull();
        new[] { adminA.Id, adminB.Id }.Should().Contain(fresh.ProcessingStartedByAdminId!.Value);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == created.Id.ToString() && a.Action == "WithdrawalProcessingStarted")).Should().Be(1);
    }

    [Fact]
    public async Task DifferentAdmin_CannotCompleteOrFail_WithdrawalClaimedByAnotherAdmin()
    {
        var (tutorUser, _, adminA) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var adminB = await SeedSecondAdminAsync();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        SetCurrentUser(adminA.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(created.Id));

        // Admin B attempts to Complete or Fail Admin A's in-progress withdrawal -> 409 Conflict
        SetCurrentUser(adminB.Id, UserRole.Admin);
        var completeAct = () => SendAsync(new CompleteWithdrawalCommand(created.Id, "FT-WRONG-ADMIN"));
        var failAct = () => SendAsync(new FailWithdrawalCommand(created.Id, "Attempting takeover failure"));

        await completeAct.Should().ThrowAsync<ConflictException>();
        await failAct.Should().ThrowAsync<ConflictException>();

        var fresh = await Db.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        fresh.Status.Should().Be(WithdrawalStatus.Processing);
        fresh.ProcessingStartedByAdminId.Should().Be(adminA.Id);
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.AvailableBalance.Should().Be(800_000m);
        wallet.WithdrawingBalance.Should().Be(200_000m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentCompleteAndFail_ExactlyOneWins_AndConservesWalletBalances()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(created.Id));

        async Task<string?> TryCompleteAsync()
        {
            try
            {
                await SendAsync(new CompleteWithdrawalCommand(created.Id, "FT-RACE-COMPLETE"));
                return "Completed";
            }
            catch (ConflictException) { return null; }
        }

        async Task<string?> TryFailAsync()
        {
            try
            {
                await SendAsync(new FailWithdrawalCommand(created.Id, "Race failure reason"));
                return "Failed";
            }
            catch (ConflictException) { return null; }
        }

        var outcomes = await Task.WhenAll(TryCompleteAsync(), TryFailAsync());
        outcomes.Count(o => o != null).Should().Be(1);

        var fresh = await Db.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.WithdrawingBalance.Should().Be(0m);

        var settlements = await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement);
        var reversals = await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalFailedAdjustmentCredit);

        if (fresh.Status == WithdrawalStatus.Completed)
        {
            wallet.AvailableBalance.Should().Be(800_000m);
            settlements.Should().Be(1);
            reversals.Should().Be(0);
        }
        else
        {
            fresh.Status.Should().Be(WithdrawalStatus.Failed);
            wallet.AvailableBalance.Should().Be(1_000_000m);
            settlements.Should().Be(0);
            reversals.Should().Be(1);
        }
    }

    [Fact]
    public async Task RollbackIntegrity_WhenAuditFailsMidTransaction_LeavesBalanceStatusLedgerAndNotificationsUnchanged()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(created.Id));

        var failingAudit = new Mock<IAuditLogService>();
        failingAudit.Setup(a => a.LogAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Guid?>(), It.IsAny<object?>(), It.IsAny<object?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Simulated audit failure"));

        using var scope = Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var actor = new TestCurrentUserService();
        actor.Set(admin.Id, UserRole.Admin);

        var handler = new CompleteWithdrawalCommandHandler(
            new RecordingEmailSender().CreateService(sp.GetRequiredService<IAppDbContext>()),
            sp.GetRequiredService<IAppDbContext>(),
            failingAudit.Object,
            actor,
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ITransactionLock>());

        var act = () => handler.Handle(new CompleteWithdrawalCommand(created.Id, "FT-ROLLBACK"), CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Simulated audit failure");

        var fresh = await Db.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        fresh.Status.Should().Be(WithdrawalStatus.Processing);

        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.AvailableBalance.Should().Be(800_000m);
        wallet.WithdrawingBalance.Should().Be(200_000m);

        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement)).Should().Be(0);
        (await Db.Notifications.CountAsync(n => n.Type == "WithdrawalCompleted" &&
            n.DeepLink == $"/tutor/wallet?tab=withdrawals&recordId={created.Id}")).Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_ProcessWithdrawal_TwoAdminsReadPendingSimultaneously_OnlyOneClaimsAndWritesAudit()
    {
        var (tutorUser, _, adminA) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var adminB = await SeedSecondAdminAsync();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        var connString = Db.Database.GetConnectionString()!;
        var clock = Scope.ServiceProvider.GetRequiredService<IClock>();
        var gateA = new SaveChangesGateInterceptor();
        var gateB = new SaveChangesGateInterceptor();

        async Task<bool> TryProcessAsync(Guid adminId, SaveChangesGateInterceptor gate)
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(gate)
                .Options;
            await using var ctx = new AppDbContext(opts, clock: clock);
            var actor = new TestCurrentUserService();
            actor.Set(adminId, UserRole.Admin);
            var handler = new ProcessWithdrawalCommandHandler(
                ctx,
                new AuditLogService(ctx, new HttpContextAccessor(), clock),
                actor,
                clock);
            try
            {
                await handler.Handle(new ProcessWithdrawalCommand(created.Id), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var taskA = Task.Run(() => TryProcessAsync(adminA.Id, gateA));
        var taskB = Task.Run(() => TryProcessAsync(adminB.Id, gateB));

        await Task.WhenAll(gateA.Arrived, gateB.Arrived).WaitAsync(TimeSpan.FromSeconds(10));
        gateA.Release();
        gateB.Release();

        var results = await Task.WhenAll(taskA, taskB).WaitAsync(TimeSpan.FromSeconds(15));
        results.Count(x => x).Should().Be(1);
        results.Count(x => !x).Should().Be(1);

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var fresh = await verifyCtx.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        fresh.Status.Should().Be(WithdrawalStatus.Processing);
        fresh.ProcessingStartedByAdminId.Should().NotBeNull();
        new[] { adminA.Id, adminB.Id }.Should().Contain(fresh.ProcessingStartedByAdminId!.Value);

        var wallet = await verifyCtx.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.AvailableBalance.Should().Be(800_000m);
        wallet.WithdrawingBalance.Should().Be(200_000m);

        (await verifyCtx.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == created.Id.ToString() && a.Action == "WithdrawalProcessingStarted")).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_CompleteVsFail_BlockedOnWithdrawalRowLock_ExactlyOneWinsAndConservesBalances()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var created = await SendAsync(new CreateWithdrawalCommand(
            Amount: 200_000m,
            BankName: "Vietcombank",
            AccountNumber: "1234567890",
            AccountHolderName: "INTEGRATION TUTOR"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(created.Id));

        var connString = Db.Database.GetConnectionString()!;
        Task<string?> completeTask;
        Task<string?> failTask;
        await using (var barrierCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Withdrawals\" WHERE \"Id\" = {created.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

            completeTask = Task.Run(async () =>
            {
                using var scope = scopeFactory.CreateScope();
                var sp = scope.ServiceProvider;
                var actor = new TestCurrentUserService();
                actor.Set(admin.Id, UserRole.Admin);
                var handler = new CompleteWithdrawalCommandHandler(
                    new RecordingEmailSender().CreateService(sp.GetRequiredService<IAppDbContext>()),
                    sp.GetRequiredService<IAppDbContext>(),
                    sp.GetRequiredService<IAuditLogService>(),
                    actor,
                    sp.GetRequiredService<IClock>(),
                    sp.GetRequiredService<ITransactionLock>());
                try
                {
                    await handler.Handle(new CompleteWithdrawalCommand(created.Id, "FT-BARRIER-COMPLETE"), CancellationToken.None);
                    return "Completed";
                }
                catch (ConflictException)
                {
                    return null;
                }
            });

            failTask = Task.Run(async () =>
            {
                using var scope = scopeFactory.CreateScope();
                var sp = scope.ServiceProvider;
                var actor = new TestCurrentUserService();
                actor.Set(admin.Id, UserRole.Admin);
                var handler = new FailWithdrawalCommandHandler(
                    new RecordingEmailSender().CreateService(sp.GetRequiredService<IAppDbContext>()),
                    sp.GetRequiredService<IAppDbContext>(),
                    sp.GetRequiredService<IClock>(),
                    sp.GetRequiredService<IAuditLogService>(),
                    actor,
                    sp.GetRequiredService<ITransactionLock>());
                try
                {
                    await handler.Handle(new FailWithdrawalCommand(created.Id, "Bank rejected transfer"), CancellationToken.None);
                    return "Failed";
                }
                catch (ConflictException)
                {
                    return null;
                }
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), completeTask, failTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var outcomes = await Task.WhenAll(completeTask, failTask).WaitAsync(TimeSpan.FromSeconds(15));
        outcomes.Count(o => o != null).Should().Be(1);

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var fresh = await verifyCtx.Withdrawals.AsNoTracking().SingleAsync(w => w.Id == created.Id);
        var wallet = await verifyCtx.Wallets.AsNoTracking().SingleAsync(w => w.Id == created.WalletId);
        wallet.WithdrawingBalance.Should().Be(0m);

        var settlements = await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement);
        var reversals = await verifyCtx.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == created.Id && t.Type == WalletTransactionType.WithdrawalFailedAdjustmentCredit);

        if (fresh.Status == WithdrawalStatus.Completed)
        {
            wallet.AvailableBalance.Should().Be(800_000m);
            settlements.Should().Be(1);
            reversals.Should().Be(0);
        }
        else
        {
            fresh.Status.Should().Be(WithdrawalStatus.Failed);
            wallet.AvailableBalance.Should().Be(1_000_000m);
            settlements.Should().Be(0);
            reversals.Should().Be(1);
        }
    }
}
