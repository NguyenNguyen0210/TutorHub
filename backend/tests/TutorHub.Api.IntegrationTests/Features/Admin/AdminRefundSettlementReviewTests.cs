using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Features.Transactions.GetAdminTransactions;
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
