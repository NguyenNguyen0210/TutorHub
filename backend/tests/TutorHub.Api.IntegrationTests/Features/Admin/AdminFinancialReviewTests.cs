using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;
using TutorHub.Application.Features.StudentWallets.AdminConfirmTopUp;
using TutorHub.Application.Features.StudentWallets.AdminFindStudentWallets;
using TutorHub.Application.Features.StudentWallets.AdminGetStudentWithdrawals;
using TutorHub.Application.Features.StudentWallets.AdminGetTopUpRequests;
using TutorHub.Application.Features.StudentWallets.AdminRejectTopUp;
using TutorHub.Application.Features.Transactions.GetAdminTransactions;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawalById;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawals;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class AdminRefundSettlementReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task SettlementRequiresOutstandingObligationAndReference_DoesNotCreditWalletOrRepeatSuccess()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60, CreatedAt = DateTime.UtcNow };
        booking.Cancel(CancelledBy.Student, "Test setup", DateTime.UtcNow);
        Db.Bookings.Add(booking);
        var refund = Transaction.CreateRefund(booking.Id, null, null, null, 100_000m, $"REF-{Guid.NewGuid():N}", "External refund", DateTime.UtcNow);
        refund.SettlementRequired = true;
        var internalRefund = Transaction.CreateRefund(booking.Id, null, null, null, 50_000m, $"REF-{Guid.NewGuid():N}", "No external obligation", DateTime.UtcNow);
        Db.Transactions.AddRange(refund, internalRefund); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var list = await SendAsync(new GetAdminTransactionsQuery(BookingId: booking.Id, SettlementRequired: true));
        list.Items.Should().ContainSingle(t => t.Id == refund.Id);
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        var endpoint = $"/api/v1/admin/disputes/refunds/{refund.Id}/callback";
        (await client.PostAsJsonAsync(endpoint, new { outcome = "Succeeded" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync($"/api/v1/admin/disputes/refunds/{internalRefund.Id}/callback", new { outcome = "Succeeded", providerReference = "BANK-123" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var walletBefore = await Db.Wallets.AsNoTracking().Where(w => w.TutorProfileId == tutor.Id).Select(w => w.AvailableBalance).SingleAsync();
        (await client.PostAsJsonAsync(endpoint, new { outcome = "Failed", failureReason = "Bank transfer not yet completed" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(endpoint, new { outcome = "Succeeded", providerReference = "BANK-RECONCILED-123" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(endpoint, new { outcome = "Succeeded", providerReference = "BANK-RECONCILED-123" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var stored = await Db.Transactions.AsNoTracking().SingleAsync(t => t.Id == refund.Id);
        stored.SettlementRequired.Should().BeFalse(); stored.Status.Should().Be(TransactionStatus.Succeeded);
        stored.PaymentGatewayRef.Should().Be(refund.PaymentGatewayRef);
        stored.ExternalSettlementRef.Should().Be("BANK-RECONCILED-123");
        (await Db.Wallets.AsNoTracking().Where(w => w.TutorProfileId == tutor.Id).Select(w => w.AvailableBalance).SingleAsync()).Should().Be(walletBefore);
        var audit = await Db.AuditLogs.AsNoTracking().SingleAsync(a => a.EntityId == refund.Id.ToString() && a.Action == "RefundSettlementSucceeded");
        using var json = JsonDocument.Parse(audit.NewValuesJson!);
        json.RootElement.GetProperty("providerReference").GetString().Should().Be("BANK-RECONCILED-123");
        SetCurrentUser(student.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        (await client.PostAsJsonAsync(endpoint, new { outcome = "Succeeded", providerReference = "BANK-123" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SettlementFailure_With1000CharReason_DoesNotOverflowDescription_AndRetrySuccessResolvesLinkedDispute()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var now = DateTime.UtcNow;

        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 1, SessionDurationMinutes = 60, CreatedAt = now };
        booking.MarkPaid(now);
        var enrollment = new Enrollment { Id = Guid.NewGuid(), BookingId = booking.Id, StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 1, SessionDurationMinutes = 60, CreatedAt = now };
        enrollment.Activate();
        var session = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1, SessionPrice = service.Price, CreatedAt = now };
        var dispute = new Dispute { Id = Guid.NewGuid(), SessionId = session.Id, InitiatorUserId = student.Id, RespondentUserId = tutorUser.Id, Reason = DisputeReason.QualityIssue, Description = "Legacy linked refund settlement dispute.", CreatedAt = now };
        dispute.ResolveByAdmin(admin.Id, DisputeResolutionDecision.StudentWinsFullRefund, "Resolved with external refund", now);

        var refund = Transaction.CreateRefund(booking.Id, session.Id, dispute.Id, null, 150_000m, $"REF-{Guid.NewGuid():N}", "External refund", now);
        refund.SettlementRequired = true;

        Db.Bookings.Add(booking);
        Db.Enrollments.Add(enrollment);
        Db.Sessions.Add(session);
        Db.Disputes.Add(dispute);
        Db.Transactions.Add(refund);
        await Db.SaveChangesAsync();

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        SetCurrentUser(admin.Id, UserRole.Admin);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));

        var longReason = new string('R', 1000);
        var endpoint = $"/api/v1/admin/disputes/refunds/{refund.Id}/callback";

        // 1. Failed with 1000-char FailureReason must succeed without PostgreSQL varchar(500) truncation on Transaction.Description.
        var failRes = await client.PostAsJsonAsync(endpoint, new { outcome = "Failed", failureReason = longReason });
        failRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var txAfterFail = await Db.Transactions.AsNoTracking().SingleAsync(t => t.Id == refund.Id);
        txAfterFail.Status.Should().Be(TransactionStatus.Failed);
        txAfterFail.Description.Should().Be("External refund");

        var disputeAfterFail = await Db.Disputes.AsNoTracking().SingleAsync(d => d.Id == dispute.Id);
        disputeAfterFail.Status.Should().Be(DisputeStatus.RequiresAdminRefundSettlement);

        var failAudit = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityId == refund.Id.ToString() && a.Action == "RefundSettlementFailed");
        using (var json = JsonDocument.Parse(failAudit.NewValuesJson!))
        {
            json.RootElement.GetProperty("reason").GetString().Should().Be(longReason);
        }

        // 2. Retry succeeds -> Refund transitions Failed -> Succeeded AND Dispute exits RequiresAdminRefundSettlement -> Resolved.
        var retryRes = await client.PostAsJsonAsync(endpoint, new { outcome = "Succeeded", providerReference = "BANK-RETRY-2026" });
        retryRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var txAfterRetry = await Db.Transactions.AsNoTracking().SingleAsync(t => t.Id == refund.Id);
        txAfterRetry.Status.Should().Be(TransactionStatus.Succeeded);
        txAfterRetry.SettlementRequired.Should().BeFalse();
        txAfterRetry.ExternalSettlementRef.Should().Be("BANK-RETRY-2026");

        var disputeAfterRetry = await Db.Disputes.AsNoTracking().SingleAsync(d => d.Id == dispute.Id);
        disputeAfterRetry.Status.Should().Be(DisputeStatus.Resolved);
    }
}

public class AdminStudentWalletReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task ConcurrentAdjustmentsAgainstSamePreview_OnlyOneCanChangeBalance()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (user, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = user.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        async Task<bool> Adjust(decimal amount)
        {
            try { await SendAsync(new AdminAdjustStudentWalletCommand(wallet.Id, amount, FinancialDirection.Credit, "Concurrent preview verification", ExpectedAvailableBalance: 0)); return true; }
            catch (ConflictException) { return false; }
        }
        var outcomes = await Task.WhenAll(Adjust(100), Adjust(200));
        outcomes.Count(success => success).Should().Be(1);
        (await Db.WalletTransactions.CountAsync(t => t.WalletId == wallet.Id)).Should().Be(1);
        (await Db.AuditLogs.CountAsync(a => a.EntityId == wallet.Id.ToString())).Should().Be(1);
    }

    [Fact]
    public async Task AdjustmentApi_RequiresAdminAndKey_ReplaysOnce_RejectsStaleAndOverdraft_AndAudits()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        wallet.CreditAvailable(1_500_000, DateTime.UtcNow);
        Db.Wallets.Add(wallet); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(admin));
        var payload = new { studentWalletId = wallet.Id, amount = 100_000, direction = "Credit", reason = "Matched support case for compensation", expectedAvailableBalance = 1_500_000 };
        const string path = "/api/v1/admin/student-wallets/adjust";
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await client.PostAsJsonAsync(path, new { payload.studentWalletId, payload.amount, payload.direction, payload.reason })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("Idempotency-Key"); client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(1_600_000);
        var ledger = await Db.WalletTransactions.AsNoTracking().SingleAsync(t => t.WalletId == wallet.Id);
        ledger.BalanceBefore.Should().Be(1_500_000); ledger.BalanceAfter.Should().Be(1_600_000);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a => a.Action == "STUDENT_WALLET_ADJUSTED" && a.EntityId == wallet.Id.ToString())).Should().Be(1);
        (await client.PostAsJsonAsync(path, payload with { amount = 200_000 })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        client.DefaultRequestHeaders.Remove("Idempotency-Key"); client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var overdraft = () => SendAsync(new AdminAdjustStudentWalletCommand(wallet.Id, 2_000_000, FinancialDirection.Debit, "Overdraft must be rejected", ExpectedAvailableBalance: 1_600_000));
        await overdraft.Should().ThrowAsync<InvalidOperationException>();
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.WalletId == wallet.Id)).Should().Be(1);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(studentUser));
        (await client.GetAsync("/api/v1/admin/student-wallets?search=" + wallet.Id)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task WalletLookupAndWithdrawalLists_AreRoleScoped_AndSearchFindsLinkedRecords()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        wallet.CreditAvailable(500_000, DateTime.UtcNow);
        var tutorWallet = await Db.Wallets.FirstAsync(w => w.UserId == tutorUser.Id);
        var topup = new TopUpRequest { Id = Guid.NewGuid(), WalletId = wallet.Id, TransferReference = "LEGACY-" + Guid.NewGuid(), Amount = 100_000, RequestedAt = DateTime.UtcNow };
        var studentWithdrawal = new Withdrawal { Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 50_000, BankName = "Bank", AccountNumber = "1234567890", AccountHolderName = "STUDENT", RequestedAt = DateTime.UtcNow };
        var tutorWithdrawal = new Withdrawal { Id = Guid.NewGuid(), WalletId = tutorWallet.Id, Amount = 50_000, BankName = "Bank", AccountNumber = "0987654321", AccountHolderName = "TUTOR", RequestedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet); Db.TopUpRequests.Add(topup); Db.Withdrawals.AddRange(studentWithdrawal, tutorWithdrawal); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var found = await SendAsync(new AdminFindStudentWalletsQuery(studentUser.Email));
        found.Items.Should().ContainSingle(w => w.Id == wallet.Id && w.AvailableBalance == 500_000);
        (await SendAsync(new AdminFindStudentWalletsQuery(wallet.Id.ToString()))).Items.Should().ContainSingle(w => w.Id == wallet.Id);
        (await SendAsync(new AdminFindStudentWalletsQuery(tutorUser.Email))).Items.Should().BeEmpty();
        (await SendAsync(new AdminFindStudentWalletsQuery(""))).Items.Should().BeEmpty();
        (await SendAsync(new AdminGetTopUpRequestsQuery(Search: topup.TransferReference))).Items.Should().ContainSingle(t => t.Id == topup.Id && t.CanManuallyReview);
        (await SendAsync(new AdminGetTopUpRequestsQuery(RecordId: topup.Id))).Items.Should().ContainSingle();
        var students = await SendAsync(new AdminGetStudentWithdrawalsQuery(PageSize: 100));
        students.Items.Should().Contain(w => w.Id == studentWithdrawal.Id).And.NotContain(w => w.Id == tutorWithdrawal.Id);
        var tutors = await SendAsync(new GetAdminWithdrawalsQuery(PageSize: 50));
        tutors.Items.Should().Contain(w => w.Id == tutorWithdrawal.Id).And.NotContain(w => w.Id == studentWithdrawal.Id);
        var wrongWallet = () => SendAsync(new AdminAdjustStudentWalletCommand(tutorWallet.Id, 1, FinancialDirection.Credit, "Must not adjust tutor from student route"));
        await wrongWallet.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task GatewayTopUp_CannotBeManuallyConfirmedOrRejected_AndNeverCreditsUnpaidMoney()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (user, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = user.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        var request = new TopUpRequest { Id = Guid.NewGuid(), WalletId = wallet.Id, TransferReference = "TOPUP" + Guid.NewGuid().ToString("N"), Amount = 5_000_000, RequestedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet); Db.TopUpRequests.Add(request); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var confirm = () => SendAsync(new AdminConfirmTopUpCommand(request.Id, "Gateway payment not actually confirmed"));
        var reject = () => SendAsync(new AdminRejectTopUpCommand(request.Id, "Manual rejection must not override gateway"));
        await confirm.Should().ThrowAsync<BadRequestException>(); await reject.Should().ThrowAsync<BadRequestException>();
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(0);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t => t.WalletId == wallet.Id)).Should().Be(0);
        (await SendAsync(new AdminGetTopUpRequestsQuery(RecordId: request.Id))).Items.Single().CanManuallyReview.Should().BeFalse();
    }
}

public class AdminTransactionReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task VietnamCalendarRange_TypeAndSort_AreAppliedBeforePagination()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var start = new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc);
        Transaction Row(DateTime date, decimal amount, TransactionType type = TransactionType.StudentRefund) => new() {
            Id = Guid.NewGuid(), BookingId = booking.Id, Type = type, Amount = amount,
            Status = TransactionStatus.Pending, CreatedAt = date, PaymentGatewayRef = "REVIEW-" + Guid.NewGuid()
        };
        var before = Row(start.AddTicks(-10), 1);
        var first = Row(start, 100);
        var second = Row(start.AddHours(23).AddMinutes(59), 300);
        var excluded = Row(start.AddDays(1), 500);
        var payment = Row(start.AddHours(2), 700, TransactionType.BookingPayment);
        Db.Transactions.AddRange(before, first, second, excluded, payment); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var date = new DateTime(2026, 11, 3);
        var filter = new GetAdminTransactionsQuery(FromDate: date, ToDate: date, BookingId: booking.Id, Type: TransactionType.StudentRefund, Sort: AdminTransactionSort.AmountDesc, PageSize: 1);
        var page1 = await SendAsync(filter);
        page1.TotalCount.Should().Be(2); page1.TotalPages.Should().Be(2);
        page1.Items.Single().Id.Should().Be(second.Id);
        (await SendAsync(filter with { PageNumber = 2 })).Items.Single().Id.Should().Be(first.Id);
        (await SendAsync(filter with { Sort = AdminTransactionSort.AmountAsc })).Items.Single().Id.Should().Be(first.Id);
        (await SendAsync(filter with { Sort = AdminTransactionSort.Oldest })).Items.Single().Id.Should().Be(first.Id);
        (await SendAsync(filter with { Sort = AdminTransactionSort.Newest })).Items.Single().Id.Should().Be(second.Id);
        (await SendAsync(new GetAdminTransactionsQuery(Search: first.Id.ToString()))).Items.Single().Id.Should().Be(first.Id);
    }

    [Fact]
    public async Task DetailAndRelatedLedger_UseRealMetadata_AndAreAdminOnly()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var now = DateTime.UtcNow;
        var payout = Transaction.CreatePayout(booking.Id, Guid.NewGuid(), null, 300_000, 0.1m, 30_000, 270_000, "REVIEW-PAYOUT-" + Guid.NewGuid(), now);
        // No session row is required for this financial-only fixture; nullable linkage stays honest.
        payout.SessionId = null;
        var refund = Transaction.CreateRefund(booking.Id, null, null, payout, 50_000, "REVIEW-REFUND-" + Guid.NewGuid(), "Refund pending reconciliation", now.AddSeconds(1));
        Db.Transactions.AddRange(payout, refund); await Db.SaveChangesAsync();
        service.SoftDelete(admin.Id, now); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        using var detail = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/admin/transactions/{refund.Id}"));
        var data = detail.RootElement.GetProperty("data");
        data.GetProperty("relatedTransactionId").GetGuid().Should().Be(payout.Id);
        data.GetProperty("serviceTitle").GetString().Should().Be(service.Title);
        data.GetProperty("refundedAt").ValueKind.Should().Be(JsonValueKind.Null);
        var related = await SendAsync(new GetAdminTransactionsQuery(BookingId: booking.Id));
        related.Items.Select(item => item.Id).Should().Contain(new[] { payout.Id, refund.Id });
        (await client.GetAsync($"/api/v1/admin/transactions/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/api/v1/admin/transactions?sort=99")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/admin/transactions?type=99")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/admin/transactions?fromDate=2026-11-04&toDate=2026-11-03")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        SetCurrentUser(student.Id, UserRole.Student);
        (await client.GetAsync($"/api/v1/admin/transactions/{refund.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

public class AdminTransactionWorkflowTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task AdminCanFindRefundByReference_WithTypeAndExactDateFilters()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        var reference = $"ledger-{Guid.NewGuid():N}";
        var transaction = Transaction.CreateRefund(booking.Id, null, null, null, 100_000m, reference, "Test refund ledger", DateTime.UtcNow);
        transaction.Status = TransactionStatus.Succeeded;
        Db.Transactions.Add(transaction);
        await Db.SaveChangesAsync();
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        SetCurrentUser(admin.Id, UserRole.Admin);
        var day = transaction.CreatedAt.AddHours(7).ToString("yyyy-MM-dd");
        var response = await client.GetAsync($"/api/v1/admin/transactions?search={reference}&status=Succeeded&fromDate={day}&toDate={day}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("data").GetProperty("items").EnumerateArray().Single();
        item.GetProperty("id").GetGuid().Should().Be(transaction.Id);
        item.GetProperty("type").GetString().Should().Be("StudentRefund");
        item.GetProperty("grossAmount").GetDecimal().Should().Be(100_000m);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        SetCurrentUser(student.Id, UserRole.Student);
        (await client.GetAsync("/api/v1/admin/transactions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

public class AdminWithdrawalReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task GlobalSummaryAndSearch_AreNotLimitedToVisiblePage_AndExcludeStudentRequests()
    {
        var (user, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(admin.Id, UserRole.Admin);
        var before = await SendAsync(new GetAdminWithdrawalSummaryQuery());
        var marker = Guid.NewGuid().ToString("N");
        SetCurrentUser(user.Id, UserRole.Tutor);
        var ids = new List<Guid>();
        for (var i = 0; i < 12; i++) ids.Add((await SendAsync(new CreateWithdrawalCommand(50_000, $"Đối soát {marker}", AccountNumber: "1234567890", AccountHolderName: "TUTOR TEST"))).Id);
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(ids[0]));
        await SendAsync(new ProcessWithdrawalCommand(ids[1]));
        await SendAsync(new CompleteWithdrawalCommand(ids[1], "BANK-REFERENCE-TEST"));
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id, CreatedAt = DateTime.UtcNow };
        wallet.CreditAvailable(100_000, DateTime.UtcNow);
        Db.Wallets.Add(wallet); await Db.SaveChangesAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var studentRequest = await SendAsync(new CreateWithdrawalCommand(50_000, "Bank", null, "1234567890", "STUDENT TEST"));
        SetCurrentUser(admin.Id, UserRole.Admin);
        var summary = await SendAsync(new GetAdminWithdrawalSummaryQuery());
        summary.TotalCount.Should().Be(before.TotalCount + 12);
        summary.PendingCount.Should().Be(before.PendingCount + 10);
        summary.ProcessingCount.Should().Be(before.ProcessingCount + 1);
        var first = await SendAsync(new GetAdminWithdrawalsQuery(Search: "doi soat " + marker, PageSize: 5));
        first.TotalCount.Should().Be(12); first.Items.Should().HaveCount(5); first.TotalPages.Should().Be(3);
        var second = await SendAsync(new GetAdminWithdrawalsQuery(Search: marker, PageSize: 5, PageNumber: 2));
        second.Items.Select(row => row.Id).Should().NotIntersectWith(first.Items.Select(row => row.Id));
        var exact = await SendAsync(new GetAdminWithdrawalsQuery(Search: ids[0].ToString()));
        exact.Items.Should().ContainSingle(row => row.Id == ids[0]);
        var studentDetail = () => SendAsync(new GetAdminWithdrawalByIdQuery(studentRequest.Id));
        await studentDetail.Should().ThrowAsync<TutorHub.Application.Common.Exceptions.NotFoundException>();
    }

    [Fact]
    public async Task CompleteApi_RequiresReconciliation_ReplaysOnce_AndDetailShowsRealLedgerSnapshots()
    {
        var (user, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(user.Id, UserRole.Tutor);
        var request = await SendAsync(new CreateWithdrawalCommand(200_000, "Vietcombank", AccountNumber: "1234567890", AccountHolderName: "TUTOR TEST"));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(request.Id));
        var held = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == request.WalletId);
        held.AvailableBalance.Should().Be(800_000); held.WithdrawingBalance.Should().Be(200_000);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(admin));
        var path = $"/api/v1/admin/withdrawals/{request.Id}/complete";
        var payload = new { bankTransferReference = "BANK20261104-TEST", reconciliationNote = "Matched bank receipt and beneficiary" };
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await client.PostAsJsonAsync(path, new { bankTransferReference = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("Idempotency-Key"); client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(path, payload)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(path, payload with { bankTransferReference = "CHANGED" })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var detail = await SendAsync(new GetAdminWithdrawalByIdQuery(request.Id));
        detail.Status.Should().Be(WithdrawalStatus.Completed);
        detail.AvailableBalanceAtRequest.Should().Be(1_000_000);
        detail.AvailableBalanceAfterReservation.Should().Be(800_000);
        detail.BankTransferReference.Should().Be(payload.bankTransferReference);
        detail.ReconciliationNote.Should().Be(payload.reconciliationNote);
        detail.ProcessingStartedAt.Should().NotBeNull(); detail.ProcessedAt.Should().NotBeNull();
        (await Db.WalletTransactions.CountAsync(t => t.WithdrawalId == request.Id && t.Type == WalletTransactionType.WithdrawalSuccessSettlement)).Should().Be(1);
        (await Db.AuditLogs.CountAsync(a => a.EntityId == request.Id.ToString() && a.Action == "WithdrawalCompleted")).Should().Be(1);
        held = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == request.WalletId);
        held.AvailableBalance.Should().Be(800_000); held.WithdrawingBalance.Should().Be(0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user));
        (await client.GetAsync("/api/v1/admin/withdrawals/summary")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"/api/v1/admin/withdrawals/{request.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task FailedRequest_RestoresHeldFunds_AndHasNoInventedTransferReference()
    {
        var (user, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(user.Id, UserRole.Tutor);
        var request = await SendAsync(new CreateWithdrawalCommand(200_000, "Bank", AccountNumber: "1234567890", AccountHolderName: "TUTOR TEST"));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ProcessWithdrawalCommand(request.Id));
        await SendAsync(new FailWithdrawalCommand(request.Id, "Beneficiary bank rejected the transfer"));
        var detail = await SendAsync(new GetAdminWithdrawalByIdQuery(request.Id));
        detail.Status.Should().Be(WithdrawalStatus.Failed);
        detail.BankTransferReference.Should().BeNull();
        detail.FailureReason.Should().Be("Beneficiary bank rejected the transfer");
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == request.WalletId);
        wallet.AvailableBalance.Should().Be(1_000_000); wallet.WithdrawingBalance.Should().Be(0);
    }
}
