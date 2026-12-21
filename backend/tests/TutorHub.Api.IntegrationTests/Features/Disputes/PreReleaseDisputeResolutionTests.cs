using TutorHub.Application.Features.Enrollments.GetEnrollmentById;
using TutorHub.Application.Features.Enrollments.GetMyEnrollments;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class PreReleaseDisputeResolutionTests : IntegrationTestBase
{
    [Fact]
    public async Task AllocationPreview_IsReadOnly_UsesSnapshotFee_AndHttpResolutionReplaysSafely()
    {
        var (adminId, studentId, session) = await SetupPaidSessionAsync();
        SetCurrentUser(studentId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, "Original report for allocation review."));
        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview.AdminMoveDisputeUnderReviewCommand(dispute.Id));
        var blocked = await SendAsync(new TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation.AdminPreviewDisputeQuery(dispute.Id, DisputeResolutionDecision.StudentWinsFullRefund));
        blocked.CanResolve.Should().BeFalse();
        SetCurrentUser(studentId, UserRole.Student);
        await SendAsync(new UploadDisputeEvidenceCommand(dispute.Id, "evidence.png", new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }), 12));
        SetCurrentUser(adminId, UserRole.Admin);
        var before = await Db.Transactions.CountAsync();
        var preview = await SendAsync(new TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation.AdminPreviewDisputeQuery(dispute.Id, DisputeResolutionDecision.StudentWinsPartialRefund, 12345.67m));
        preview.CanResolve.Should().BeTrue();
        (preview.StudentRefund + preview.TutorNet + preview.PlatformFee).Should().Be(session.SessionPrice);
        preview.PlatformFee.Should().Be(Math.Round((session.SessionPrice - 12345.67m) * session.Enrollment.PlatformFeeRate, 2, MidpointRounding.AwayFromZero));
        (await Db.Transactions.CountAsync()).Should().Be(before);
        var list = await SendAsync(new TutorHub.Application.Features.Disputes.AdminGetDisputes.AdminGetDisputesQuery(Search: dispute.Id.ToString()));
        list.Items.Should().ContainSingle(d => d.Id == dispute.Id && d.ServiceTitle != "");
        var admin = await Db.Users.SingleAsync(u => u.Id == adminId);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Authentication.IJwtService>().GenerateAccessToken(admin));
        var payload = new { decision = "StudentWinsPartialRefund", customRefundAmount = 12345.67m, adminNotes = "Reviewed all evidence and allocated tuition." };
        using var missingKey = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(client, $"/api/v1/admin/disputes/{dispute.Id}/resolve", payload);
        missingKey.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var first = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(client, $"/api/v1/admin/disputes/{dispute.Id}/resolve", payload);
        first.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        using var replay = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(client, $"/api/v1/admin/disputes/{dispute.Id}/resolve", payload);
        replay.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync());
        (await Db.Transactions.CountAsync(t => t.DisputeId == dispute.Id && t.Type == TransactionType.StudentRefund)).Should().Be(1);
        var after = await SendAsync(new TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation.AdminPreviewDisputeQuery(dispute.Id, DisputeResolutionDecision.StudentWinsFullRefund));
        after.CanResolve.Should().BeFalse();
    }

    public PreReleaseDisputeResolutionTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Guid AdminId, Guid StudentUserId, Session Session)> SetupPaidSessionAsync()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var bookingDto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == bookingDto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        var session = await Db.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile)
            .FirstAsync(s => s.Enrollment.BookingId == booking.Id && s.SessionNumber == 1);

        // Schedule in the past at domain level and transition to AwaitingPayout (grace period).
        session.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        session.TryStartGracePeriod(DateTime.UtcNow, TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();

        return (admin.Id, studentUser.Id, session);
    }

    [Fact]
    public async Task PreRelease_StudentFullRefund_DebitsEscrowAndRecordsPendingRefund()
    {
        // Arrange
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "The tutor did not attend the scheduled session at all."));

        dispute.HoldType.Should().Be(FinancialHoldType.EscrowHold);

        await SendAsync(new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "chat-log.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }),
            FileSizeBytes: 12));

        // Act
        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            DisputeId: dispute.Id,
            Decision: DisputeResolutionDecision.StudentWinsFullRefund,
            CustomRefundAmount: null,
            AdminNotes: "Full refund granted to student."));
        SetCurrentUser(studentUserId, UserRole.Student);
        var detail = await SendAsync(new GetEnrollmentByIdQuery(session.EnrollmentId));
        var summary = (await SendAsync(new GetMyEnrollmentsQuery())).Items.Single(e => e.Id == session.EnrollmentId);
        Assert.Equal((0m, 300000m), (detail.ReleasedAmount, detail.RefundedAmount));
        Assert.Equal((0m, 300000m), (summary.ReleasedAmount, summary.RefundedAmount));
        Assert.Equal(600_000m, detail.TotalPrice - detail.ReleasedAmount - detail.RefundedAmount);


        // Assert
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId);
        wallet.PendingBalance.Should().Be(600_000m);
        wallet.AvailableBalance.Should().Be(1_000_000m);

        var refundTx = await Db.Transactions.AsNoTracking().FirstOrDefaultAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Should().NotBeNull();
        refundTx!.Amount.Should().Be(300_000m);
        refundTx.Status.Should().Be(TransactionStatus.Succeeded);
    }

    [Fact]
    public async Task PreRelease_TutorWins_DebitsEscrowAndCreditsNet()
    {
        // Arrange
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "The student claims tutor was late and session quality was bad."));

        dispute.HoldType.Should().Be(FinancialHoldType.EscrowHold);

        await SendAsync(new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "notes.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }),
            FileSizeBytes: 12));

        // Act
        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            DisputeId: dispute.Id,
            Decision: DisputeResolutionDecision.TutorWinsReleaseEarning,
            CustomRefundAmount: null,
            AdminNotes: "Tutor fulfilled all requirements; full earning released."));
        SetCurrentUser(studentUserId, UserRole.Student);
        var detail = await SendAsync(new GetEnrollmentByIdQuery(session.EnrollmentId));
        var summary = (await SendAsync(new GetMyEnrollmentsQuery())).Items.Single(e => e.Id == session.EnrollmentId);
        Assert.Equal((300000m, 0m), (detail.ReleasedAmount, detail.RefundedAmount));
        Assert.Equal((300000m, 0m), (summary.ReleasedAmount, summary.RefundedAmount));
        Assert.Equal(600_000m, detail.TotalPrice - detail.ReleasedAmount - detail.RefundedAmount);


        // Assert
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId);
        wallet.PendingBalance.Should().Be(600_000m);
        wallet.AvailableBalance.Should().Be(1_270_000m);

        var payoutTx = await Db.Transactions.AsNoTracking().FirstOrDefaultAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        payoutTx.Should().NotBeNull();
        payoutTx!.Amount.Should().Be(300_000m);
        payoutTx.PlatformFeeAmount.Should().Be(30_000m);
        payoutTx.PayoutAmount.Should().Be(270_000m);
    }

    [Fact]
    public async Task PreRelease_PartialRefund_ConservesMoney()
    {
        // Arrange
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "Partial coverage of curriculum during the scheduled session."));

        dispute.HoldType.Should().Be(FinancialHoldType.EscrowHold);

        await SendAsync(new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "screenshot.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }),
            FileSizeBytes: 12));

        // Act
        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            DisputeId: dispute.Id,
            Decision: DisputeResolutionDecision.StudentWinsPartialRefund,
            CustomRefundAmount: 100_000m,
            AdminNotes: "Partial refund granted based on submitted evidence."));
        SetCurrentUser(studentUserId, UserRole.Student);
        var detail = await SendAsync(new GetEnrollmentByIdQuery(session.EnrollmentId));
        var summary = (await SendAsync(new GetMyEnrollmentsQuery())).Items.Single(e => e.Id == session.EnrollmentId);
        Assert.Equal((200000m, 100000m), (detail.ReleasedAmount, detail.RefundedAmount));
        Assert.Equal((200000m, 100000m), (summary.ReleasedAmount, summary.RefundedAmount));
        Assert.Equal(600_000m, detail.TotalPrice - detail.ReleasedAmount - detail.RefundedAmount);


        // Assert
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId);
        wallet.PendingBalance.Should().Be(600_000m);
        wallet.AvailableBalance.Should().Be(1_180_000m);

        var refundTx = await Db.Transactions.AsNoTracking().FirstOrDefaultAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Should().NotBeNull();
        refundTx!.Amount.Should().Be(100_000m);
        refundTx.Status.Should().Be(TransactionStatus.Succeeded);

        var payoutTx = await Db.Transactions.AsNoTracking().FirstOrDefaultAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        payoutTx.Should().NotBeNull();
        payoutTx!.Amount.Should().Be(200_000m);
        payoutTx.PlatformFeeAmount.Should().Be(20_000m);
        payoutTx.PayoutAmount.Should().Be(180_000m);

        (refundTx.Amount + payoutTx.PayoutAmount + payoutTx.PlatformFeeAmount).Should().Be(300_000m);

        var refundLedger = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.ReferenceId == dispute.Id && wt.Type == WalletTransactionType.RefundCredit);
        refundLedger.ReferenceType.Should().Be("DisputeResolution");
        refundLedger.Description.Should().Be($"Hoàn tiền giải quyết tranh chấp Buổi #{session.SessionNumber}");
        refundLedger.Reason.Should().BeNull();
        refundLedger.WithdrawalId.Should().BeNull();
        refundLedger.DisputeId.Should().Be(dispute.Id);
        refundLedger.CreatedByUserId.Should().Be(adminId);
        refundLedger.BalanceBefore.Should().Be(0m);
        refundLedger.BalanceAfter.Should().Be(100_000m);
    }

    [Fact]
    public async Task HttpResolve_RejectsMissingDecision_InvalidEnum_ExcessPrecision_AndSecondResolveWithNewIdempotencyKey()
    {
        var (adminId, studentId, session) = await SetupPaidSessionAsync();
        SetCurrentUser(studentId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, "Dispute for HTTP validation checks."));
        await SendAsync(new UploadDisputeEvidenceCommand(dispute.Id, "evidence.png", new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }), 12));

        SetCurrentUser(adminId, UserRole.Admin);
        var admin = await Db.Users.SingleAsync(u => u.Id == adminId);
        using var client = Factory.CreateClient();
        var token = Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Authentication.IJwtService>().GenerateAccessToken(admin);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        // 1. Missing decision MUST NOT default to StudentWinsFullRefund (0) — must return 400.
        using (var missingDecisionReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            missingDecisionReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            missingDecisionReq.Content = System.Net.Http.Json.JsonContent.Create(new { adminNotes = "Missing decision field should fail." });
            using var missingDecisionRes = await client.SendAsync(missingDecisionReq);
            missingDecisionRes.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        }

        // 2. Invalid enum value must return 400.
        using (var invalidEnumReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            invalidEnumReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            invalidEnumReq.Content = System.Net.Http.Json.JsonContent.Create(new { decision = 99, adminNotes = "Invalid enum value." });
            using var invalidEnumRes = await client.SendAsync(invalidEnumReq);
            invalidEnumRes.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        }

        // 3. Refund amount with > 2 decimal places (200000.005) must return 400 on both Preview and Resolve.
        using (var precisionPreview = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(
            client,
            $"/api/v1/admin/disputes/{dispute.Id}/allocation-preview",
            new { decision = "StudentWinsPartialRefund", customRefundAmount = 200_000.005m, adminNotes = "Excess precision preview." }))
        {
            precisionPreview.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        }

        using (var precisionResolveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            precisionResolveReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            precisionResolveReq.Content = System.Net.Http.Json.JsonContent.Create(new { decision = "StudentWinsPartialRefund", customRefundAmount = 200_000.005m, adminNotes = "Excess precision resolve." });
            using var precisionResolveRes = await client.SendAsync(precisionResolveReq);
            precisionResolveRes.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        }

        // 4. First valid resolve succeeds; same Idempotency-Key replays 200; different Idempotency-Key returns 409.
        var key1 = Guid.NewGuid().ToString();
        var validPayload = new { decision = "TutorWinsReleaseEarning", customRefundAmount = (decimal?)null, adminNotes = "Tutor wins after reviewing evidence." };
        using (var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            req1.Headers.Add("Idempotency-Key", key1);
            req1.Content = System.Net.Http.Json.JsonContent.Create(validPayload);
            (await client.SendAsync(req1)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        }
        using (var replayReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            replayReq.Headers.Add("Idempotency-Key", key1);
            replayReq.Content = System.Net.Http.Json.JsonContent.Create(validPayload);
            (await client.SendAsync(replayReq)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        }
        using (var secondKeyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/disputes/{dispute.Id}/resolve"))
        {
            secondKeyReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            secondKeyReq.Content = System.Net.Http.Json.JsonContent.Create(validPayload);
            (await client.SendAsync(secondKeyReq)).StatusCode.Should().Be(System.Net.HttpStatusCode.Conflict);
        }

        (await Db.Transactions.AsNoTracking().CountAsync(t => t.DisputeId == dispute.Id && t.Type == TransactionType.SessionPayoutCredit)).Should().Be(1);
    }

    [Fact]
    public async Task ResolveFromUnderReview_RecordsAccuratePreviousStatusInAuditLog_ForBothDismissAndFinancial()
    {
        // Case A: Financial resolution from UnderReview
        var (adminId1, studentId1, session1) = await SetupPaidSessionAsync();
        SetCurrentUser(studentId1, UserRole.Student);
        var dispute1 = await SendAsync(new CreateDisputeCommand(session1.Id, DisputeReason.QualityIssue, "Issue to verify audit old status on financial resolve."));
        await SendAsync(new UploadDisputeEvidenceCommand(dispute1.Id, "proof.png", new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }), 12));

        SetCurrentUser(adminId1, UserRole.Admin);
        await SendAsync(new TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview.AdminMoveDisputeUnderReviewCommand(dispute1.Id));
        await SendAsync(new AdminResolveDisputeCommand(dispute1.Id, DisputeResolutionDecision.TutorWinsReleaseEarning, null, "Resolved from UnderReview."));

        var audit1 = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityId == dispute1.Id.ToString() && a.Action == "DisputeResolved");
        using (var oldJson1 = System.Text.Json.JsonDocument.Parse(audit1.OldValuesJson!))
        {
            oldJson1.RootElement.GetProperty("status").GetString().Should().Be("UnderReview");
        }

        // Case B: Dismissal from UnderReview (does not mutate any wallet)
        var (adminId2, studentId2, session2) = await SetupPaidSessionAsync();
        SetCurrentUser(studentId2, UserRole.Student);
        var dispute2 = await SendAsync(new CreateDisputeCommand(session2.Id, DisputeReason.QualityIssue, "Issue to verify audit old status on dismissal."));

        SetCurrentUser(adminId2, UserRole.Admin);
        await SendAsync(new TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview.AdminMoveDisputeUnderReviewCommand(dispute2.Id));
        var previewDismiss = await SendAsync(new TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation.AdminPreviewDisputeQuery(
            dispute2.Id, DisputeResolutionDecision.DismissedNoFinancialChange));
        previewDismiss.CanResolve.Should().BeTrue();
        previewDismiss.UnchangedAmount.Should().Be(session2.SessionPrice);

        await SendAsync(new AdminResolveDisputeCommand(dispute2.Id, DisputeResolutionDecision.DismissedNoFinancialChange, null, "Dismissed from UnderReview."));

        var audit2 = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityId == dispute2.Id.ToString() && a.Action == "DisputeResolved");
        using (var oldJson2 = System.Text.Json.JsonDocument.Parse(audit2.OldValuesJson!))
        {
            oldJson2.RootElement.GetProperty("status").GetString().Should().Be("UnderReview");
        }
    }

    [Fact]
    public async Task PartialRefund_WhenTutorGrossPositiveAndTutorNetZero_StillRecordsPayoutTransactionAndConservesMoney()
    {
        var (adminId, studentId, session) = await SetupPaidSessionAsync();
        // Set 50% fee rate so TutorGross = 0.01 rounds to PlatformFee = 0.01 and TutorNet = 0.00.
        var enrollment = await Db.Enrollments.SingleAsync(e => e.Id == session.EnrollmentId);
        enrollment.PlatformFeeRate = 0.50m;
        await Db.SaveChangesAsync();

        SetCurrentUser(studentId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, "Edge case where TutorGross > 0 but TutorNet == 0."));
        await SendAsync(new UploadDisputeEvidenceCommand(dispute.Id, "proof.png", new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }), 12));

        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            dispute.Id,
            DisputeResolutionDecision.StudentWinsPartialRefund,
            299_999.99m,
            "Partial refund leaving 0.01 gross consumed by 50% rounded fee."));

        var payoutTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.DisputeId == dispute.Id && t.Type == TransactionType.SessionPayoutCredit);
        payoutTx.Amount.Should().Be(0.01m);
        payoutTx.PlatformFeeAmount.Should().Be(0.01m);
        payoutTx.PayoutAmount.Should().Be(0.00m);

        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.DisputeId == dispute.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Amount.Should().Be(299_999.99m);
        (refundTx.Amount + payoutTx.PlatformFeeAmount + payoutTx.PayoutAmount).Should().Be(300_000m);

        // No tutor available balance credit ledger entry when TutorNet == 0.
        (await Db.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.DisputeId == dispute.Id && wt.Type == WalletTransactionType.SessionPayoutCredit))
            .Should().Be(0);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Concurrent_AdminResolveDispute_And_AutoPayout_AreMutuallyExclusive()
    {
        var (adminId, studentId, session) = await SetupPaidSessionAsync();
        SetCurrentUser(studentId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, "Concurrent resolve vs auto-payout test."));
        await SendAsync(new UploadDisputeEvidenceCommand(dispute.Id, "proof.png", new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }), 12));

        // Simulate grace period already elapsed and clear HasIssueReport flag to force a real DB lock race on Session.
        var deadline = session.GracePeriodEndsAt!.Value;
        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        var resolveTask = Task.Run(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(adminId, UserRole.Admin);
            var handler = new AdminResolveDisputeCommandHandler(
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>(),
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Time.IClock>(),
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Auditing.IAuditLogService>(),
                actor,
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Features.StudentWallets.Services.IStudentWalletService>(),
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Concurrency.ITransactionLock>());
            await handler.Handle(
                new AdminResolveDisputeCommand(dispute.Id, DisputeResolutionDecision.StudentWinsFullRefund, null, "Concurrent resolve."),
                CancellationToken.None);
        });

        var payoutTask = Task.Run(async () =>
        {
            var payoutService = new TutorHub.Application.Features.Sessions.Payouts.SessionPayoutService(
                scopeFactory,
                new FixedClock(deadline.AddMinutes(5)),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<TutorHub.Application.Features.Sessions.Payouts.SessionPayoutService>.Instance);
            await payoutService.ProcessDueSessionsAsync(CancellationToken.None);
        });

        await Task.WhenAll(resolveTask, payoutTask);

        // Dispute resolved with full refund; AutoPayout must NOT double-release tutor payout or double-debit Pending.
        var finalSession = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        finalSession.Status.Should().Be(SessionStatus.Completed);
        finalSession.IsPayoutReleased.Should().BeFalse();

        (await Db.Transactions.AsNoTracking().CountAsync(t => t.SessionId == session.Id && t.Type == TransactionType.StudentRefund)).Should().Be(1);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit)).Should().Be(0);

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId);
        tutorWallet.PendingBalance.Should().Be(600_000m);
        tutorWallet.AvailableBalance.Should().Be(1_000_000m);
    }

    private sealed class FixedClock(DateTime utcNow) : TutorHub.Application.Abstractions.Time.IClock
    {
        public DateTime UtcNow => utcNow;
    }
}
