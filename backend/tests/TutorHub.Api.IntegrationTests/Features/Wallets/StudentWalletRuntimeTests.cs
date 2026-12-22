using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;
using TutorHub.Application.Features.StudentWallets.AdminGetStudentWithdrawals;
using TutorHub.Application.Features.StudentWallets.AdminGetTopUpRequests;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Application.Features.StudentWallets.GetMyTopUpRequests;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Users.GetAdminUserById;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Application.Features.Wallets.GetMyWallet;
using TutorHub.Application.Features.Wallets.GetMyWithdrawals;
using TutorHub.Application.Features.Wallets.GetWalletStatement;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class StudentWalletRuntimeTests : IntegrationTestBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public StudentWalletRuntimeTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private HttpClient CreateAuthenticatedClient(User user)
    {
        SetCurrentUser(user.Id, user.Role);
        var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(user));
        return client;
    }

    [Theory]
    [InlineData("pay", "pay")]
    [InlineData("withdraw", "withdraw")]
    [InlineData("pay", "withdraw")]
    public async Task CompetingDebits_OnlyOneSpendsBalance_EvenAfterReplay(string first, string second)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        using var client = CreateAuthenticatedClient(studentUser);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        wallet.CreditAvailable(booking.TotalPrice, DateTime.UtcNow);
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();

        async Task<HttpResponseMessage> DebitAsync(string operation, string key)
        {
            using var request = operation == "pay"
                ? new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/{booking.Id}/wallet")
                : new HttpRequestMessage(HttpMethod.Post, "/api/v1/wallets/me/withdrawals")
                {
                    Content = JsonContent.Create(new CreateWithdrawalCommand(
                        booking.TotalPrice, "Vietcombank", "VCB", "1234567890", "INTEGRATION STUDENT"))
                };
            request.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(request);
        }

        var firstKey = Guid.NewGuid().ToString("N");
        var secondKey = Guid.NewGuid().ToString("N");
        var results = await Task.WhenAll(DebitAsync(first, firstKey), DebitAsync(second, secondKey));
        using var winner = results.Single(r => r.IsSuccessStatusCode);
        using var loser = results.Single(r => !r.IsSuccessStatusCode);
        loser.StatusCode.Should().Be(first == "pay" && second == "pay" ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest);
        var (operation, key) = winner == results[0] ? (first, firstKey) : (second, secondKey);
        var paid = operation == "pay";
        winner.StatusCode.Should().Be(paid ? HttpStatusCode.OK : HttpStatusCode.Created);
        using var replay = await DebitAsync(operation, key);
        replay.StatusCode.Should().Be(winner.StatusCode);
        replay.Headers.GetValues("Idempotency-Replay").Should().ContainSingle().Which.Should().Be("true");

        var fresh = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id);
        fresh.AvailableBalance.Should().Be(0m);
        fresh.WithdrawingBalance.Should().Be(paid ? 0m : booking.TotalPrice);
        var debit = await Db.WalletTransactions.AsNoTracking().SingleAsync(t => t.WalletId == wallet.Id);
        debit.Amount.Should().Be(booking.TotalPrice);
        debit.Type.Should().Be(paid ? WalletTransactionType.CoursePaymentDebit : WalletTransactionType.WithdrawalDebit);
        (await Db.Withdrawals.CountAsync(w => w.WalletId == wallet.Id)).Should().Be(paid ? 0 : 1);
        (await Db.Enrollments.CountAsync(e => e.BookingId == booking.Id)).Should().Be(paid ? 1 : 0);
        (await Db.Transactions.CountAsync(t => t.BookingId == booking.Id && t.Status == TransactionStatus.Held))
            .Should().Be(paid ? 1 : 0);
        (await Db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status
            .Should().Be(paid ? BookingStatus.Paid : BookingStatus.Holding);
    }

    [Fact]
    public async Task WalletHistories_QueryMappedWalletIdAndKeepStudentOwnership()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (_, otherTutor, otherAdmin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (otherUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, otherTutor, otherAdmin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        var topUp = new TopUpRequest { Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 150_000m, TransferReference = $"HISTORY-{Guid.NewGuid():N}", RequestedAt = DateTime.UtcNow };
        var withdrawal = new Withdrawal { Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 50_000m, BankName = "Vietcombank", AccountNumber = "1234567890", AccountHolderName = "TEST STUDENT", RequestedAt = DateTime.UtcNow };
        var entry = new WalletTransaction { Id = Guid.NewGuid(), WalletId = wallet.Id, Type = WalletTransactionType.TopUpCredit, Direction = FinancialDirection.Credit, Amount = 150_000m, BalanceBefore = 0, BalanceAfter = 150_000m, CreatedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet);
        Db.TopUpRequests.Add(topUp);
        Db.Withdrawals.Add(withdrawal);
        Db.WalletTransactions.Add(entry);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        (await SendAsync(new GetMyWalletQuery())).Id.Should().Be(wallet.Id);
        (await SendAsync(new GetMyTopUpRequestsQuery())).Items.Should().ContainSingle(x => x.Id == topUp.Id && x.StudentWalletId == wallet.Id);
        (await SendAsync(new GetMyWithdrawalsQuery())).Items.Should().ContainSingle(x => x.Id == withdrawal.Id && x.StudentWalletId == wallet.Id);
        var statement = await SendAsync(new GetWalletStatementQuery());
        statement.Items.Should().ContainSingle(x =>
            x.Id == entry.Id &&
            x.WalletId == wallet.Id &&
            x.BalanceBucket == WalletBalanceBucket.Available);

        SetCurrentUser(otherUser.Id, UserRole.Student);
        (await SendAsync(new GetMyTopUpRequestsQuery())).Items.Should().BeEmpty();
        (await SendAsync(new GetMyWithdrawalsQuery())).Items.Should().BeEmpty();
        (await SendAsync(new GetWalletStatementQuery())).Items.Should().BeEmpty();

        SetCurrentUser(admin.Id, UserRole.Admin);
        (await SendAsync(new AdminGetTopUpRequestsQuery(PageSize: 100))).Items.Should().Contain(x => x.Id == topUp.Id && x.StudentWalletId == wallet.Id);
        (await SendAsync(new AdminGetStudentWithdrawalsQuery(PageSize: 100))).Items.Should().Contain(x => x.Id == withdrawal.Id && x.StudentWalletId == wallet.Id);
    }

    [Fact]
    public async Task AdminAdjustment_LocksTheUnifiedWalletTable()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var updated = await SendAsync(new AdminAdjustStudentWalletCommand(wallet.Id, 100_000m, FinancialDirection.Credit, "Integration adjustment regression"));
        updated.AvailableBalance.Should().Be(100_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(x => x.WalletId == wallet.Id)).Should().Be(1);
    }

    [Fact]
    public async Task VnPayTopUp_CreatesWalletWithoutAnInvalidInclude()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);

        var redirect = await SendAsync(new CreateVnPayTopUpCommand(150_000m, "127.0.0.1"));

        redirect.PaymentUrl.Should().NotBeNullOrWhiteSpace();
        (await Db.Wallets.AsNoTracking().CountAsync(w =>
            w.UserId == studentUser.Id && w.StudentProfileId == student.Id)).Should().Be(1);
    }

    [Fact]
    public async Task AdminTutorDetail_ReadsWalletThroughMappedUserNavigation()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(admin.Id, UserRole.Admin);

        var detail = await SendAsync(new GetAdminUserByIdQuery(tutorUser.Id));

        detail.TutorProfile.Should().NotBeNull();
        detail.TutorProfile!.WalletBalance.Should().Be(1_000_000m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task ConcurrentRefunds_WhenStudentWalletDoesNotYetExist_ProvisionOnceAndConserveTotal()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        // Intentionally NO wallet row seeded for studentUser!
        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse();

        var connString = Db.Database.GetConnectionString()!;
        var txLock = Factory.Services.GetRequiredService<ITransactionLock>();
        var gateA = new SqlMatchGateInterceptor("INSERT INTO \"Wallets\"");
        var gateB = new SqlMatchGateInterceptor("INSERT INTO \"Wallets\"");
        var pidA = new BackendPidCaptureInterceptor();
        var pidB = new BackendPidCaptureInterceptor();
        var holdBeforeCommitA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedBeforeCommitA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task RunRefundAsync(
            decimal amount,
            string tag,
            SqlMatchGateInterceptor insertGate,
            BackendPidCaptureInterceptor pidCapture,
            bool holdBeforeCommit)
        {
            var opts = new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(insertGate, pidCapture)
                .Options;
            await using var db = new TutorHub.Infrastructure.Persistence.AppDbContext(opts);
            var walletService = new StudentWalletService(db, txLock);

            await using var tx = await txLock.BeginTransactionAsync(db, CancellationToken.None);
            var now = DateTime.UtcNow;
            await walletService.EnsureWalletExistsAsync(student.Id, studentUser.Id, now, CancellationToken.None);
            var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(db, txLock, studentUser.Id, studentUser.Id, CancellationToken.None);
            await walletService.CreditRefundAsync(
                lockedStudentWallet: lockedWallets.Single(),
                studentProfileId: student.Id,
                studentUserId: studentUser.Id,
                amount: amount,
                now: now,
                entry: new WalletLedgerEntry(
                    WalletTransactionType.RefundCredit,
                    ReferenceType: "ConcurrentRefundTest",
                    ReferenceId: Guid.NewGuid(),
                    Description: $"Concurrent refund {tag}"),
                cancellationToken: CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
            if (holdBeforeCommit)
            {
                reachedBeforeCommitA.TrySetResult();
                await holdBeforeCommitA.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            if (tx is not null) await tx.CommitAsync(CancellationToken.None);
        }

        var taskA = Task.Run(() => RunRefundAsync(200_000m, "A", gateA, pidA, holdBeforeCommit: true));
        var taskB = Task.Run(() => RunRefundAsync(300_000m, "B", gateB, pidB, holdBeforeCommit: false));

        try
        {
            // Prove both connections reached first-time wallet INSERT simultaneously while no wallet exists.
            await Task.WhenAll(gateA.Arrived, gateB.Arrived).WaitAsync(TimeSpan.FromSeconds(10));

            // Let A insert & hold the uncommitted unique index row lock, then release B and prove B genuinely
            // blocks in PostgreSQL waiting on A's exact backend PID before A commits.
            gateA.Release();
            await reachedBeforeCommitA.Task.WaitAsync(TimeSpan.FromSeconds(10));
            gateB.Release();
            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db,
                pidA.CurrentPid,
                () => [pidB.CurrentPid],
                expectedWaiterCount: 1,
                timeout: TimeSpan.FromSeconds(10),
                taskA,
                taskB);
        }
        finally
        {
            gateA.Release();
            gateB.Release();
            holdBeforeCommitA.TrySetResult();
        }

        await Task.WhenAll(taskA, taskB).WaitAsync(TimeSpan.FromSeconds(15));

        await using var verifyDb = new TutorHub.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>().UseNpgsql(connString).Options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        wallet.StudentProfileId.Should().Be(student.Id);
        wallet.AvailableBalance.Should().Be(500_000m);

        var ledgers = await verifyDb.WalletTransactions.AsNoTracking()
            .Where(t => t.WalletId == wallet.Id)
            .OrderBy(t => t.BalanceBefore)
            .ToListAsync();
        ledgers.Should().HaveCount(2);
        ledgers[0].BalanceBefore.Should().Be(0m);
        ledgers[0].BalanceAfter.Should().Be(200_000m);
        ledgers[1].BalanceBefore.Should().Be(200_000m);
        ledgers[1].BalanceAfter.Should().Be(500_000m);
    }

    [Fact]
    public async Task CreditRefund_OnLegacyWalletMissingStudentProfileId_LinksProfileAndCreditsBalance()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var legacyWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = null,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        Db.Wallets.Add(legacyWallet);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var txLock = Scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();
        var now = DateTime.UtcNow;
        await using var tx = await txLock.BeginTransactionAsync(Db, CancellationToken.None);
        await walletService.EnsureWalletExistsAsync(student.Id, studentUser.Id, now, CancellationToken.None);
        // EnsureWalletExistsAsync must NOT mutate an existing wallet's StudentProfileId before locking.
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == legacyWallet.Id)).StudentProfileId.Should().BeNull();

        var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(Db, txLock, studentUser.Id, studentUser.Id, CancellationToken.None);
        await walletService.CreditRefundAsync(
            lockedStudentWallet: lockedWallets.Single(),
            studentProfileId: student.Id,
            studentUserId: studentUser.Id,
            amount: 125_000m,
            now: now,
            entry: new WalletLedgerEntry(
                WalletTransactionType.RefundCredit,
                ReferenceType: "LegacyWalletRefund",
                ReferenceId: Guid.NewGuid(),
                Description: "Refund to legacy wallet missing StudentProfileId"),
            cancellationToken: CancellationToken.None);
        await Db.SaveChangesAsync();
        await tx!.CommitAsync();

        var fresh = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == legacyWallet.Id);
        fresh.StudentProfileId.Should().Be(student.Id);
        fresh.AvailableBalance.Should().Be(125_000m);
    }

    [Fact]
    public async Task CreditRefund_RejectsWrongTransactionTypeAndWithdrawalMetadata_WithoutMutatingBalanceOrLedger()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var now = DateTime.UtcNow;
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = now,
            UpdatedAt = now
        };
        wallet.CreditAvailable(100_000m, now);
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();

        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();

        foreach (var wrongType in new[] { WalletTransactionType.TopUpCredit, WalletTransactionType.WithdrawalDebit, WalletTransactionType.AdjustmentCredit })
        {
            await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                    wallet,
                    student.Id,
                    studentUser.Id,
                    50_000m,
                    now,
                    new WalletLedgerEntry(wrongType, ReferenceType: "BadType", ReferenceId: Guid.NewGuid(), Description: "Invalid"),
                    CancellationToken.None))
                .Should().ThrowAsync<ArgumentException>();
        }

        await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                wallet,
                student.Id,
                studentUser.Id,
                50_000m,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.RefundCredit,
                    ReferenceType: "WithdrawalLeak",
                    ReferenceId: Guid.NewGuid(),
                    Description: "Must reject WithdrawalId",
                    WithdrawalId: Guid.NewGuid()),
                CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>()
            .WithMessage("*WithdrawalId*");

        wallet.AvailableBalance.Should().Be(100_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == wallet.Id)).Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50000)]
    public async Task CreditRefund_ZeroOrNegativeAmount_IsNoOpWithoutCreatingWalletOrLedger(decimal amount)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();

        await walletService.CreditRefundAsync(
            lockedStudentWallet: null,
            studentProfileId: student.Id,
            studentUserId: studentUser.Id,
            amount: amount,
            now: DateTime.UtcNow,
            entry: new WalletLedgerEntry(
                WalletTransactionType.RefundCredit,
                ReferenceType: "ZeroRefund",
                ReferenceId: Guid.NewGuid(),
                Description: "Zero or negative refund"),
            cancellationToken: CancellationToken.None);
        await Db.SaveChangesAsync();

        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task CreditRefund_RejectsWrongOwnerWalletMismatchedProfileAndDetachedWallet_NeverOverwritesLink()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentA, profileA, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (_, otherTutor, otherAdmin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentB, profileB, _) = await SeedHelper.SeedMarketplaceAsync(Db, otherTutor, otherAdmin.Id);
        var now = DateTime.UtcNow;

        var walletB = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentB.Id,
            StudentProfileId = profileB.Id,
            CreatedAt = now,
            UpdatedAt = now
        };
        Db.Wallets.Add(walletB);
        await Db.SaveChangesAsync();

        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();
        var validEntry = new WalletLedgerEntry(
            WalletTransactionType.RefundCredit,
            ReferenceType: "OwnershipGuardTest",
            ReferenceId: Guid.NewGuid(),
            Description: "Guard test");

        // 1. Wallet belonging to studentB passed for studentA must fail without mutating balance or profile link.
        await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                walletB, profileA.Id, studentA.Id, 100_000m, now, validEntry, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to StudentProfile*");

        // 2. Wallet belonging to studentB's UserId but passed with mismatched StudentProfileId must fail without overwriting link.
        await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                walletB, profileA.Id, studentB.Id, 100_000m, now, validEntry, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*does not belong to StudentProfile*");

        // 3. Detached wallet passed for studentB must be rejected.
        var detachedWallet = new Wallet
        {
            Id = walletB.Id,
            UserId = studentB.Id,
            StudentProfileId = profileB.Id,
            CreatedAt = now,
            UpdatedAt = now
        };
        await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                detachedWallet, profileB.Id, studentB.Id, 100_000m, now, validEntry, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*must be tracked by the current DbContext*");

        // 4. Positive refund without a pre-locked wallet must fail rather than issuing an out-of-order fallback lock.
        await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                lockedStudentWallet: null, profileB.Id, studentB.Id, 100_000m, now, validEntry, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*pre-locked student wallet*");

        // 5. EnsureWalletExistsAsync + ordered pair lock must also refuse overwriting an existing mismatched StudentProfileId.
        var txLock = Scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        await using (var tx = await txLock.BeginTransactionAsync(Db, CancellationToken.None))
        {
            await walletService.EnsureWalletExistsAsync(profileA.Id, studentB.Id, now, CancellationToken.None);
            var lockedB = (await WalletLockHelper.LockByUserIdsAsync(Db, txLock, studentB.Id, studentB.Id, CancellationToken.None)).Single();
            await FluentActions.Awaiting(() => walletService.CreditRefundAsync(
                    lockedB, profileA.Id, studentB.Id, 100_000m, now, validEntry, CancellationToken.None))
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*does not belong to StudentProfile*");
            await tx!.RollbackAsync();
        }

        var freshWalletB = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == walletB.Id);
        freshWalletB.StudentProfileId.Should().Be(profileB.Id);
        freshWalletB.AvailableBalance.Should().Be(0m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(wt => wt.WalletId == walletB.Id)).Should().Be(0);
    }

    [Fact]
    public async Task StudentWalletService_MissingStudentProfile_ThrowsNotFound_NeverUsesGuidEmpty()
    {
        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();
        var act = () => walletService.EnsureWalletIdAsync(Guid.NewGuid(), DateTime.UtcNow, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task AdminAdjustStudentWallet_HttpOverdraft_Returns409Conflict_AndRollsBackCleanly()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        wallet.CreditAvailable(100_000m, DateTime.UtcNow);
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var adminClient = CreateAuthenticatedClient(admin);
        adminClient.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));

        var response = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/student-wallets/adjust",
            new
            {
                studentWalletId = wallet.Id,
                amount = 250_000m,
                direction = "Debit",
                reason = "Overdraft debit must return 409 Conflict",
                expectedAvailableBalance = 100_000m
            });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(100_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.WalletId == wallet.Id)).Should().Be(0);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a => a.EntityId == wallet.Id.ToString())).Should().Be(0);
    }

    [Fact]
    public async Task CanonicalWalletEndpoint_ServesStudentAndTutor_ExposesBalanceBuckets_AndRemovesLegacyRouteAliases()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db, availableBalance: 500_000m);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, (await Db.TutorProfiles.FirstAsync(t => t.UserId == tutorUser.Id)), admin.Id);

        // Tutor: canonical /api/v1/wallets/me works; legacy /api/v1/tutors/me/wallet is gone (404)
        using var tutorClient = CreateAuthenticatedClient(tutorUser);
        var tutorWalletResp = await tutorClient.GetAsync("/api/v1/wallets/me");
        tutorWalletResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var tutorWalletBody = await tutorWalletResp.Content.ReadFromJsonAsync<ApiResponse<WalletDto>>(JsonOptions);
        tutorWalletBody!.Data!.AvailableBalance.Should().Be(500_000m);

        (await tutorClient.GetAsync("/api/v1/tutors/me/wallet")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Student without wallet: /api/v1/wallets/me returns 200 with zero balances without creating a row;
        // legacy /api/v1/students/me/wallet returns 404.
        using var studentClient = CreateAuthenticatedClient(studentUser);
        var studentWalletResp = await studentClient.GetAsync("/api/v1/wallets/me");
        studentWalletResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var studentWalletBody = await studentWalletResp.Content.ReadFromJsonAsync<ApiResponse<WalletDto>>(JsonOptions);
        studentWalletBody!.Data!.Id.Should().Be(Guid.Empty);
        studentWalletBody.Data.AvailableBalance.Should().Be(0m);
        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == studentUser.Id)).Should().BeFalse();

        (await studentClient.GetAsync("/api/v1/students/me/wallet")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WithdrawalLifecycle_SingleLedgerEntryPerMutation_AndConsistentBalanceBuckets()
    {
        var (tutorUser, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db, availableBalance: 400_000m);
        var walletId = await Db.Wallets.AsNoTracking().Where(w => w.UserId == tutorUser.Id).Select(w => w.Id).SingleAsync();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var withdrawal = await SendAsync(new CreateWithdrawalCommand(
            Amount: 150_000m,
            BankName: "Vietcombank",
            BankCode: "VCB",
            AccountNumber: "0123456789",
            AccountHolderName: "INTEGRATION TUTOR",
            Note: "Verify single add and bucket separation"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(withdrawal.Id));
        await SendAsync(new CompleteWithdrawalCommand(withdrawal.Id));

        // Verify EF Core persisted exactly 1 WithdrawalDebit (Available) + 1 WithdrawalSuccessSettlement (Withdrawing)
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var walletOverview = await SendAsync(new GetMyWalletQuery());
        walletOverview.AvailableBalance.Should().Be(250_000m);
        walletOverview.PendingWithdrawal.Should().Be(0m);
        walletOverview.TotalBalance.Should().Be(250_000m);

        var statement = await SendAsync(new GetWalletStatementQuery());
        statement.Items.Should().HaveCount(2);
        statement.Items.Should().ContainSingle(i =>
            i.Type == WalletTransactionType.WithdrawalDebit &&
            i.BalanceBucket == WalletBalanceBucket.Available &&
            i.BalanceBefore == 400_000m &&
            i.BalanceAfter == 250_000m);
        statement.Items.Should().ContainSingle(i =>
            i.Type == WalletTransactionType.WithdrawalSuccessSettlement &&
            i.BalanceBucket == WalletBalanceBucket.Withdrawing &&
            i.BalanceBefore == 150_000m &&
            i.BalanceAfter == 0m);
    }

    [Fact]
    public async Task RegisterStudent_EagerlyCreatesUnifiedWalletLinkedToStudentProfile()
    {
        var email = $"eager.wallet.{Guid.NewGuid():N}@test.local";
        var registered = await SendAsync(new RegisterCommand(email, "Password123!", "Eager Wallet Student", "0912345678", UserRole.Student));

        var studentProfile = await Db.StudentProfiles.AsNoTracking().SingleAsync(s => s.UserId == registered.UserId);
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == registered.UserId);
        wallet.StudentProfileId.Should().Be(studentProfile.Id);
        wallet.AvailableBalance.Should().Be(0m);
        wallet.PendingBalance.Should().Be(0m);
        wallet.WithdrawingBalance.Should().Be(0m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task CreateVnPayTopUp_DoesNotLockExistingWallet_HandlesConcurrentFirstTopUpsReplayAndLegacyWallet()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        // 1. Two concurrent first-time top-up requests with DISTINCT Idempotency-Keys (student has NO wallet yet):
        //    provisions exactly one wallet via ON CONFLICT, leaves balance 0, and replay returns cached response.
        var (firstStudent, firstProfile, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        (await Db.Wallets.AsNoTracking().AnyAsync(w => w.UserId == firstStudent.Id)).Should().BeFalse();

        using var client1 = CreateAuthenticatedClient(firstStudent);
        using var client2 = CreateAuthenticatedClient(firstStudent);

        async Task<HttpResponseMessage> PostTopUpAsync(HttpClient client, string key, decimal amount = 150_000m)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/wallets/me/top-up/vnpay")
            {
                Content = JsonContent.Create(new { amount })
            };
            req.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(req);
        }

        var keyA = $"topup-{Guid.NewGuid():N}";
        var keyB = $"topup-{Guid.NewGuid():N}";
        var firstResponses = await Task.WhenAll(
            PostTopUpAsync(client1, keyA),
            PostTopUpAsync(client2, keyB)).WaitAsync(TimeSpan.FromSeconds(15));

        firstResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        var bodyA = await firstResponses[0].Content.ReadFromJsonAsync<ApiResponse<TutorHub.Application.Features.StudentWallets.DTOs.VnPayTopUpRedirectDto>>(JsonOptions);
        var bodyB = await firstResponses[1].Content.ReadFromJsonAsync<ApiResponse<TutorHub.Application.Features.StudentWallets.DTOs.VnPayTopUpRedirectDto>>(JsonOptions);
        bodyA!.Data!.TopUpRequestId.Should().NotBe(bodyB!.Data!.TopUpRequestId);

        // Replay with keyA returns cached response without creating a 3rd TopUpRequest.
        using var replayResp = await PostTopUpAsync(client1, keyA);
        replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
        replayResp.Headers.GetValues("Idempotency-Replay").Should().ContainSingle().Which.Should().Be("true");
        var replayBody = await replayResp.Content.ReadFromJsonAsync<ApiResponse<TutorHub.Application.Features.StudentWallets.DTOs.VnPayTopUpRedirectDto>>(JsonOptions);
        replayBody!.Data!.TopUpRequestId.Should().Be(bodyA.Data.TopUpRequestId);

        var createdWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == firstStudent.Id);
        createdWallet.StudentProfileId.Should().Be(firstProfile.Id);
        createdWallet.AvailableBalance.Should().Be(0m);
        createdWallet.PendingBalance.Should().Be(0m);
        createdWallet.WithdrawingBalance.Should().Be(0m);
        (await Db.TopUpRequests.AsNoTracking().CountAsync(t => t.WalletId == createdWallet.Id)).Should().Be(2);

        // 2. Existing linked wallet: CreateVnPayTopUp does NOT acquire FOR UPDATE on Wallets.
        //    - FOR SHARE blocks any FOR UPDATE on Wallets while allowing PostgreSQL's FK FOR KEY SHARE on TopUpRequests INSERT.
        //    - SqlCommandRecorder independently proves zero FOR UPDATE queries are issued on "Wallets".
        await using (var walletShareTx = await Db.Database.BeginTransactionAsync())
        {
            await Db.Wallets
                .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"Id\" = {createdWallet.Id} FOR SHARE")
                .AsNoTracking()
                .FirstAsync();

            using var nonBlockingResp = await PostTopUpAsync(client1, $"topup-unlocked-{Guid.NewGuid():N}")
                .WaitAsync(TimeSpan.FromSeconds(5));
            nonBlockingResp.StatusCode.Should().Be(HttpStatusCode.OK);
            await walletShareTx.CommitAsync();
        }

        var topUpSqlRecorder = new SqlCommandRecorder();
        var topUpDbOptions = new DbContextOptionsBuilder<TutorHub.Infrastructure.Persistence.AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString)
            .AddInterceptors(topUpSqlRecorder)
            .Options;
        await using (var recordedDb = new TutorHub.Infrastructure.Persistence.AppDbContext(topUpDbOptions))
        {
            var actor = new TestCurrentUserService();
            actor.Set(firstStudent.Id, UserRole.Student);
            var walletService = new TutorHub.Application.Features.StudentWallets.Services.StudentWalletService(
                recordedDb,
                Factory.Services.GetRequiredService<ITransactionLock>());
            var handler = new CreateVnPayTopUpCommandHandler(
                recordedDb,
                actor,
                Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Payments.IPaymentGateway>(),
                StubIntegrationClock.Instance,
                walletService);
            var dto = await handler.Handle(new CreateVnPayTopUpCommand(150_000m, "127.0.0.1"), CancellationToken.None);
            dto.PaymentUrl.Should().NotBeNullOrWhiteSpace();
        }

        topUpSqlRecorder.Commands
            .Where(sql => sql.Contains("\"Wallets\"", StringComparison.Ordinal)
                && sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty("CreateVnPayTopUp must not acquire FOR UPDATE on Wallets when creating a Pending top-up");

        // 3. Legacy wallet missing StudentProfileId link: EnsureWalletIdAsync backfills StudentProfileId
        //    without mutating balance, and duplicate concurrent IPNs credit the wallet exactly once.
        var legacyStudent = new User
        {
            Id = Guid.NewGuid(),
            Email = $"legacy.topup.{Guid.NewGuid():N}@test.local",
            PasswordHash = SeedHelper.DemoPasswordHash,
            FullName = "Legacy TopUp Student",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var legacyProfile = new StudentProfile
        {
            Id = Guid.NewGuid(),
            UserId = legacyStudent.Id
        };
        var legacyWallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = legacyStudent.Id,
            StudentProfileId = null,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        Db.Users.Add(legacyStudent);
        Db.StudentProfiles.Add(legacyProfile);
        Db.Wallets.Add(legacyWallet);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var topUp = await SendAsAsync(legacyStudent.Id, UserRole.Student, new CreateVnPayTopUpCommand(200_000m, "127.0.0.1"));
        var linkedLegacyWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == legacyWallet.Id);
        linkedLegacyWallet.StudentProfileId.Should().Be(legacyProfile.Id);
        linkedLegacyWallet.AvailableBalance.Should().Be(0m);

        var vnPayOpts = Factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TutorHub.Infrastructure.Payments.VnPay.VnPayOptions>>().Value;
        var lib = new TutorHub.Infrastructure.Payments.VnPay.VnPayLibrary();
        lib.AddRequestData("vnp_TmnCode", vnPayOpts.TmnCode);
        lib.AddRequestData("vnp_CurrCode", "VND");
        lib.AddRequestData("vnp_TxnRef", topUp.MerchantReference);
        lib.AddRequestData("vnp_Amount", TutorHub.Infrastructure.Payments.VnPay.VnPayLibrary.FormatMinorUnits(200_000m));
        lib.AddRequestData("vnp_ResponseCode", "00");
        lib.AddRequestData("vnp_TransactionStatus", "00");
        lib.AddRequestData("vnp_TransactionNo", "654321987");
        var ipnUrl = lib.CreateRequestUrl("/api/v1/payments/vnpay/ipn", vnPayOpts.HashSecret);

        using var ipnClient1 = Factory.CreateClient();
        using var ipnClient2 = Factory.CreateClient();

        await using (var ipnBarrier = await Db.Database.BeginTransactionAsync())
        {
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);
            await Db.TopUpRequests
                .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"Id\" = {topUp.TopUpRequestId} FOR UPDATE")
                .AsNoTracking()
                .FirstAsync();

            var ipn1 = ipnClient1.GetAsync(ipnUrl);
            var ipn2 = ipnClient2.GetAsync(ipnUrl);
            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, blockerPid, minimumWaiters: 2, expectedWaitingTasks: [ipn1, ipn2]);
            }
            finally
            {
                await ipnBarrier.CommitAsync();
            }

            var responses = await Task.WhenAll(ipn1, ipn2).WaitAsync(TimeSpan.FromSeconds(15));
            var codes = new List<string>();
            foreach (var r in responses)
            {
                r.EnsureSuccessStatusCode();
                var json = await r.Content.ReadFromJsonAsync<JsonElement>();
                codes.Add(json.GetProperty("RspCode").GetString()!);
            }
            codes.Should().BeEquivalentTo(["00", "02"]);
        }

        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == legacyWallet.Id)).AvailableBalance.Should().Be(200_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.ReferenceId == topUp.TopUpRequestId && t.Type == WalletTransactionType.TopUpCredit)).Should().Be(1);
    }

    private sealed class SqlMatchGateInterceptor(string sqlSubstring) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Arrived => _arrived.Task;
        public void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(sqlSubstring, StringComparison.Ordinal))
            {
                _arrived.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return result;
        }
    }
}
