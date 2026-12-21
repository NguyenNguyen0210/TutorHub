using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class StudentWithdrawalSettlementTests : IntegrationTestBase
{
    public StudentWithdrawalSettlementTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task StudentWithdrawal_Completion_RequiresIdempotencyAndBankRef_ClearsHeldBalanceAndAudits()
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
        wallet.CreditAvailable(300_000m, DateTime.UtcNow);
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var request = new CreateWithdrawalCommand(
            200_000m, "Vietcombank", "VCB", "1234567890", "INTEGRATION STUDENT");
        var belowMinimum = () => SendAsync(request with { Amount = 49_999m });
        var rejected = await belowMinimum.Should().ThrowAsync<BadRequestException>();
        rejected.Which.Errors.Should().ContainSingle(error => error.Contains("at least"));

        var requested = await SendAsync(request);
        var requestNotice = await Db.Notifications.AsNoTracking()
            .SingleAsync(n => n.UserId == studentUser.Id && n.Type == NotificationTypes.WithdrawalRequested);
        requestNotice.DeepLink.Should().Be($"/student/wallet?tab=withdrawals&recordId={requested.Id}");

        SetCurrentUser(admin.Id, UserRole.Admin);

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));

        (await client.PostAsync($"/api/v1/admin/student-wallets/withdrawals/{requested.Id}/process", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var completePath = $"/api/v1/admin/student-wallets/withdrawals/{requested.Id}/complete";
        var payload = new { bankTransferReference = "FT20261215-STUDENT", reconciliationNote = "Matched bank receipt" };

        // Missing Idempotency-Key -> 400
        (await client.PostAsJsonAsync(completePath, payload)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Missing BankTransferReference -> 400
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        (await client.PostAsJsonAsync(completePath, new { bankTransferReference = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Valid Complete + replay with same Idempotency-Key -> both 200, settled ONCE
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        (await client.PostAsJsonAsync(completePath, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(completePath, payload)).StatusCode.Should().Be(HttpStatusCode.OK);

        var fresh = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id);
        fresh.AvailableBalance.Should().Be(100_000m);
        fresh.WithdrawingBalance.Should().Be(0m);

        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.WithdrawalId == requested.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement))
            .Should().Be(1);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == requested.Id.ToString() && a.Action == "WithdrawalProcessingStarted")).Should().Be(1);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == requested.Id.ToString() && a.Action == "WithdrawalCompleted")).Should().Be(1);
    }

    [Fact]
    public async Task StudentWithdrawal_Failure_WritesUnifiedLedgerTypeWithdrawalIdAndAuditLog()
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
        wallet.CreditAvailable(300_000m, DateTime.UtcNow);
        Db.Wallets.Add(wallet);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var requested = await SendAsync(new CreateWithdrawalCommand(
            150_000m, "Vietcombank", "VCB", "1234567890", "INTEGRATION STUDENT"));

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(requested.Id, ExpectedOwnerRole: UserRole.Student));
        await SendAsync(new FailWithdrawalCommand(requested.Id, "Beneficiary account closed by bank", ExpectedOwnerRole: UserRole.Student));

        var fresh = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id);
        fresh.AvailableBalance.Should().Be(300_000m);
        fresh.WithdrawingBalance.Should().Be(0m);

        var reversal = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(t => t.WithdrawalId == requested.Id && t.Type == WalletTransactionType.WithdrawalFailedAdjustmentCredit);
        reversal.ReferenceType.Should().Be("Withdrawal");
        reversal.ReferenceId.Should().Be(requested.Id);
        reversal.BalanceBefore.Should().Be(150_000m);
        reversal.BalanceAfter.Should().Be(300_000m);

        (await Db.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == requested.Id.ToString() && a.Action == "WithdrawalFailed")).Should().Be(1);
    }
}
