using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        async Task RunRefundAsync(decimal amount, string tag)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
            var walletService = scope.ServiceProvider.GetRequiredService<IStudentWalletService>();

            await using var tx = await txLock.BeginTransactionAsync(db, CancellationToken.None);
            await walletService.CreditRefundAsync(
                student.Id,
                amount,
                "ConcurrentRefundTest",
                Guid.NewGuid(),
                $"Concurrent refund {tag}",
                DateTime.UtcNow,
                CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
            if (tx is not null) await tx.CommitAsync(CancellationToken.None);
        }

        await Task.WhenAll(
            RunRefundAsync(200_000m, "A"),
            RunRefundAsync(300_000m, "B"));

        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        wallet.StudentProfileId.Should().Be(student.Id);
        wallet.AvailableBalance.Should().Be(500_000m);

        var ledgers = await Db.WalletTransactions.AsNoTracking()
            .Where(t => t.WalletId == wallet.Id)
            .OrderBy(t => t.BalanceBefore)
            .ToListAsync();
        ledgers.Should().HaveCount(2);
        ledgers[0].BalanceBefore.Should().Be(0m);
        ledgers[1].BalanceBefore.Should().Be(ledgers[0].BalanceAfter);
        ledgers[1].BalanceAfter.Should().Be(500_000m);
    }

    [Fact]
    public async Task StudentWalletService_MissingStudentProfile_ThrowsNotFound_NeverUsesGuidEmpty()
    {
        var walletService = Scope.ServiceProvider.GetRequiredService<IStudentWalletService>();
        var act = () => walletService.GetOrCreateWalletAsync(Guid.NewGuid(), DateTime.UtcNow, CancellationToken.None);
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
}
