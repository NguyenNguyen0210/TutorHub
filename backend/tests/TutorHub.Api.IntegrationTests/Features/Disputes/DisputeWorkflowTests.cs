using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using TutorHub.Api.Realtime;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;
using TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Disputes.GetMyDisputes;
using TutorHub.Application.Features.Disputes.SubmitDisputeResponse;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Time;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// grace-period (pre-release) dispute settlement on real Postgres —
/// EscrowHold, partial refund from Pending escrow, and anti-chaining rule
/// anti-chaining enforcement inside SaveChangesAsync.
/// 12h-grace rule: post-release sessions are deemed accepted and cannot be disputed.
/// </summary>
public class DisputeFlowTests : IntegrationTestBase
{
    public DisputeFlowTests(IntegrationWebApplicationFactory factory)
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

        // Schedule in the past at domain level (availability is handler-level concern).
        session.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        session.TryStartGracePeriod(DateTime.UtcNow.AddHours(-2), TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();

        return (admin.Id, studentUser.Id, session);
    }

    [Fact]
    public async Task ReportingAnIssue_NotifiesEachParticipantOnce()
    {
        var (_, studentId, session) = await SetupPaidSessionAsync();
        var tutorId = session.Enrollment.TutorProfile.UserId;

        var dispute = await SendAsync(new CreateDisputeCommand(
            session.Id, DisputeReason.QualityIssue, "The session ended earlier than scheduled."));

        var notices = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == studentId || n.UserId == tutorId)
            .Where(n => n.Type == NotificationTypes.DisputeCreated || n.Type == "SessionIssueReported")
            .ToListAsync();

        notices.Select(n => n.UserId).Should().BeEquivalentTo(new[] { studentId, tutorId });
        notices.Should().OnlyContain(n => n.Type == NotificationTypes.DisputeCreated &&
            n.IsCritical && n.DeepLink == $"/app/disputes/{dispute.Id}");
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task GracePeriodDispute_PartialRefund_SettlesFromPendingEscrow()
    {
        // Arrange: session is inside its 12h grace window (pre-release, not paid out).
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();

        // Act: student disputes pre-release, admin grants partial refund of 100k on 300k gross.
        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "The tutor ended the session 20 minutes early, verified by chat log."));

        dispute.HoldType.Should().Be(FinancialHoldType.EscrowHold);

        // Q3: financial resolution requires at least one evidence.
        await SendAsync(new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "chat-screenshot.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }),
            FileSizeBytes: 12));

        SetCurrentUser(adminId, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(
            DisputeId: dispute.Id,
            Decision: DisputeResolutionDecision.StudentWinsPartialRefund,
            CustomRefundAmount: 100_000m,
            AdminNotes: "Partially upheld with chat evidence."));

        // Assert: StudentRefund(100k) from Pending escrow; tutor keeps 200k gross
        // (fee 20k, net 180k). No post-release fee-reversal transaction exists.
        var refund = await Db.Transactions.AsNoTracking().FirstAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.StudentRefund);
        refund.Amount.Should().Be(100_000m);
        refund.Status.Should().Be(TransactionStatus.Succeeded);

        var reversals = await Db.Transactions.AsNoTracking().CountAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.PlatformFeeReversal);
        reversals.Should().Be(0);

        var payoutTx = await Db.Transactions.AsNoTracking().FirstAsync(t =>
            t.SessionId == session.Id && t.Type == TransactionType.SessionPayoutCredit);
        payoutTx.Amount.Should().Be(200_000m);
        payoutTx.PlatformFeeAmount.Should().Be(20_000m);
        payoutTx.PayoutAmount.Should().Be(180_000m);

        var enrollment = await Db.Enrollments.AsNoTracking().FirstAsync(e => e.BookingId == payoutTx.BookingId);
        var wallet = await Db.Wallets.AsNoTracking().FirstAsync(w => w.TutorProfileId == enrollment.TutorProfileId);
        // 1,000,000 seeded + 180,000 tutor net = 1,180,000.
        wallet.AvailableBalance.Should().Be(1_180_000m);

        var studentWallet = await Db.Wallets.AsNoTracking()
            .FirstAsync(w => w.UserId == studentUserId && w.StudentProfileId != null);
        studentWallet.AvailableBalance.Should().Be(100_000m);

        var refundLedger = await Db.WalletTransactions.AsNoTracking().SingleAsync(t =>
            t.WalletId == studentWallet.Id && t.ReferenceId == dispute.Id);
        refundLedger.Amount.Should().Be(100_000m);
        refundLedger.BalanceBefore.Should().Be(0m);
        refundLedger.BalanceAfter.Should().Be(100_000m);

        var completed = await Db.Sessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
        completed.Status.Should().Be(SessionStatus.Completed);
        completed.IsPayoutReleased.Should().BeTrue();
    }

    [Fact]
    public async Task DuplicateActiveDispute_ThrowsConflict()
    {
        // Arrange
        var (_, studentUserId, session) = await SetupPaidSessionAsync();

        SetCurrentUser(studentUserId, UserRole.Student);
        await SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "First dispute with sufficient description length."));

        // Act
        var act = () => SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "Second dispute with sufficient description length."));

        // Assert
        await act.Should().ThrowAsync<TutorHub.Application.Common.Exceptions.ConflictException>();
    }

    [Fact]
    public async Task ChainedAdjustment_ThrowsInsideSaveChanges()
    {
        // Arrange: a settled payout + a first-level refund adjustment.
        // BookingId must reference a real booking (FK).
        var (_, _, session) = await SetupPaidSessionAsync();
        var bookingId = (await Db.Enrollments.AsNoTracking()
            .FirstAsync(e => e.Id == session.EnrollmentId)).BookingId;
        var now = DateTime.UtcNow;
        var payoutTx = Transaction.CreatePayout(
            bookingId: bookingId,
            sessionId: session.Id,
            disputeId: null,
            gross: 300_000m,
            feeRate: 0.10m,
            feeAmount: 30_000m,
            netPayout: 270_000m,
            paymentGatewayRef: $"DisputeChainPayout-{Guid.NewGuid():N}",
            now: now);
        var firstRefund = Transaction.CreateRefund(
            bookingId: payoutTx.BookingId,
            sessionId: session.Id,
            disputeId: null,
            originalPayout: payoutTx,
            amount: 50_000m,
            paymentGatewayRef: $"DisputeChainRefund1-{Guid.NewGuid():N}",
            description: "First refund",
            now: now);
        Db.Transactions.AddRange(payoutTx, firstRefund);
        await Db.SaveChangesAsync();

        // Act & Assert: Domain factory forbids chaining a second adjustment onto a refund.
        var domainAct = () => Transaction.CreateRefund(
            bookingId: payoutTx.BookingId,
            sessionId: session.Id,
            disputeId: null,
            originalPayout: firstRefund,
            amount: 10_000m,
            paymentGatewayRef: $"DisputeChainRefund2-{Guid.NewGuid():N}",
            description: "Invalid chained refund",
            now: now);
        domainAct.Should().Throw<ArgumentException>()
            .WithMessage("*original payout transaction*");

        // Defense-in-depth: AppDbContext in-memory guard also blocks EF bypass.
        var chained = new Transaction
        {
            Id = Guid.NewGuid(),
            BookingId = payoutTx.BookingId,
            SessionId = session.Id,
            Amount = 10_000m,
            Type = TransactionType.StudentRefund,
            Status = TransactionStatus.Pending,
            CreatedAt = now
        };
        Db.Transactions.Add(chained);
        Db.Entry(chained).Property(nameof(Transaction.RelatedTransactionId)).CurrentValue = firstRefund.Id;

        var act = () => Db.SaveChangesAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ConcurrentDisputeFiling_ForSameSession_AllowsExactlyOneAndRejectsSecondWithConflict()
    {
        var (_, studentUserId, session) = await SetupPaidSessionAsync();
        var tutorUserId = (await Db.Enrollments.AsNoTracking()
            .Include(e => e.TutorProfile)
            .SingleAsync(e => e.Id == session.EnrollmentId)).TutorProfile.UserId;

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        async Task<bool> TryFileAsync(Guid actorId, UserRole role, string desc)
        {
            using var scope = scopeFactory.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(actorId, role);
            var handler = new CreateDisputeCommandHandler(
                new RecordingEmailSender().CreateService(scope.ServiceProvider.GetRequiredService<IAppDbContext>()),
                scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
                scope.ServiceProvider.GetRequiredService<IClock>(),
                actor,
                scope.ServiceProvider.GetRequiredService<ITransactionLock>());
            try
            {
                await handler.Handle(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, desc), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(
            TryFileAsync(studentUserId, UserRole.Student, "Student concurrent dispute filing for the same session."),
            TryFileAsync(tutorUserId, UserRole.Tutor, "Tutor concurrent dispute filing for the same session."));

        results.Count(x => x).Should().Be(1);
        results.Count(x => !x).Should().Be(1);
        (await Db.Disputes.AsNoTracking().CountAsync(d => d.SessionId == session.Id)).Should().Be(1);
    }

    [Fact]
    public async Task AdminMoveUnderReview_WritesAuditLog_AndXminConflictMapsTo409()
    {
        var (adminId, studentUserId, session) = await SetupPaidSessionAsync();
        SetCurrentUser(studentUserId, UserRole.Student);
        var dispute = await SendAsync(new CreateDisputeCommand(
            session.Id, DisputeReason.QualityIssue, "Dispute filed to verify UnderReview audit and xmin concurrency."));

        SetCurrentUser(adminId, UserRole.Admin);
        var moved = await SendAsync(new AdminMoveDisputeUnderReviewCommand(dispute.Id));
        moved.Status.Should().Be(DisputeStatus.UnderReview);

        var audit = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityName == "Dispute" && a.EntityId == dispute.Id.ToString() && a.Action == "DisputeMovedUnderReview");
        audit.UserId.Should().Be(adminId);

        // Verify PostgreSQL xmin optimistic concurrency raises DbUpdateConcurrencyException on stale entity update
        // AND GlobalExceptionHandler maps DbUpdateConcurrencyException to HTTP 409 Conflict.
        using var scopeA = Factory.Services.CreateScope();
        using var scopeB = Factory.Services.CreateScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();

        var dA = await dbA.Disputes.SingleAsync(d => d.Id == dispute.Id);
        var dB = await dbB.Disputes.SingleAsync(d => d.Id == dispute.Id);

        dA.DismissByAdmin(adminId, "Admin A closed first.", DateTime.UtcNow);
        await dbA.SaveChangesAsync();

        dB.DismissByAdmin(adminId, "Admin B stale write.", DateTime.UtcNow.AddSeconds(1));
        var staleSave = () => dbB.SaveChangesAsync();
        await staleSave.Should().ThrowAsync<DbUpdateConcurrencyException>();

        // Verify GlobalExceptionHandler maps DbUpdateConcurrencyException -> 409 Conflict.
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();
        var exceptionHandler = Scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Diagnostics.IExceptionHandler>();
        var handled = await exceptionHandler.TryHandleAsync(httpContext, new DbUpdateConcurrencyException("stale xmin"), CancellationToken.None);
        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict);
    }
}

public class DisputeResponseTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private async Task<(Guid DisputeId, Guid StudentId, Guid TutorId, Guid AdminId)> ArrangeDispute()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var dto = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.Include(x => x.StudentProfile).Include(x => x.TutorProfile).FirstAsync(x => x.Id == dto.Id);
        await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();
        var session = await Db.Sessions.FirstAsync(x => x.Enrollment.BookingId == booking.Id && x.SessionNumber == 1);
        session.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        session.TryStartGracePeriod(DateTime.UtcNow.AddHours(-2), TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();
        var dispute = await SendAsync(new CreateDisputeCommand(session.Id, DisputeReason.QualityIssue, "Student explanation of a lesson quality issue."));
        return (dispute.Id, student.Id, tutor.UserId, admin.Id);
    }

    [Fact]
    public async Task ParticipantList_IncludesRealCourseAndParticipantContext_WithoutExposingItToOthers()
    {
        var (id, student, tutor, admin) = await ArrangeDispute();
        var studentUser = await Db.Users.SingleAsync(x => x.Id == student);
        var tutorUser = await Db.Users.SingleAsync(x => x.Id == tutor);
        studentUser.FullName = "Student context name";
        tutorUser.FullName = "Tutor context name";
        studentUser.AvatarUrl = "https://example.test/student.png";
        tutorUser.AvatarUrl = "https://example.test/tutor.png";
        await Db.SaveChangesAsync();
        foreach (var participant in new[] { studentUser, tutorUser })
        {
            SetCurrentUser(participant.Id, participant.Role);
            var item = (await SendAsync(new GetMyDisputesQuery())).Single(x => x.Id == id);
            item.StudentName.Should().Be(studentUser.FullName);
            item.TutorName.Should().Be(tutorUser.FullName);
            item.StudentAvatarUrl.Should().Be(studentUser.AvatarUrl);
            item.TutorAvatarUrl.Should().Be(tutorUser.AvatarUrl);
            item.ServiceTitle.Should().Be("Integration Package");
            item.SubjectName.Should().StartWith("Subject ");
            item.Reason.Should().Be(DisputeReason.QualityIssue);
            item.SessionNumber.Should().Be(1);
            item.UpdatedAt.Should().NotBeNull();
        }
        SetCurrentUser(admin, UserRole.Admin);
        (await SendAsync(new GetMyDisputesQuery())).Should().NotContain(x => x.Id == id);
    }

    [Fact]
    public async Task ParticipantTextOnlyResponse_IsDurableAndVisibleToBothSidesAndAdmin_WithoutChangingMoney()
    {
        var (id, student, tutor, admin) = await ArrangeDispute();
        var transactions = await Db.Transactions.CountAsync();
        var wallets = await Db.Wallets.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.AvailableBalance, x.PendingBalance }).ToListAsync();
        SetCurrentUser(tutor, UserRole.Tutor);
        var command = new SubmitDisputeResponseCommand(id, Guid.NewGuid(), "  I taught the complete lesson and can explain the timeline.  ");
        await Assert.ThrowsAsync<NotFoundException>(() => SendAsync(command with { DisputeId = Guid.NewGuid() }));
        var response = await SendAsync(command);
        response.Content.Should().Be(command.Content.Trim());
        response.AuthorUserId.Should().Be(tutor);
        response.AuthorRole.Should().Be(UserRole.Tutor);
        response.AuthorName.Should().NotBeEmpty();
        var replay = await SendAsync(command);
        replay.Id.Should().Be(response.Id);
        (await Db.DisputeResponses.CountAsync(x => x.DisputeId == id)).Should().Be(1);
        SetCurrentUser(student, UserRole.Student);
        (await SendAsync(new GetMyDisputesQuery())).Single(x => x.Id == id).Responses.Single().Content.Should().Be(response.Content);
        SetCurrentUser(admin, UserRole.Admin);
        (await SendAsync(new AdminGetDisputeInvestigationQuery(id))).Dispute.Responses.Single().Id.Should().Be(response.Id);
        (await Db.Transactions.CountAsync()).Should().Be(transactions);
        (await Db.Wallets.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.AvailableBalance, x.PendingBalance }).ToListAsync()).Should().BeEquivalentTo(wallets);
    }

    [Fact]
    public async Task ResponseRejectsOutsidersInvalidContentReusedIdsAndNewSubmissionsAfterClosure()
    {
        var (id, student, tutor, admin) = await ArrangeDispute();
        var command = new SubmitDisputeResponseCommand(id, Guid.NewGuid(), "A participant explanation with enough useful detail.");
        SetCurrentUser(admin, UserRole.Admin);
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(command));
        SetCurrentUser(tutor, UserRole.Tutor);
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(command with { Content = " " }));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(command with { Content = new string('a', 10001) }));
        await SendAsync(command);
        await Assert.ThrowsAsync<ConflictException>(() => SendAsync(command with { Content = "Different content cannot replace the original explanation." }));
        SetCurrentUser(student, UserRole.Student);
        await Assert.ThrowsAsync<ConflictException>(() => SendAsync(command));
        SetCurrentUser(admin, UserRole.Admin);
        await SendAsync(new AdminResolveDisputeCommand(id, DisputeResolutionDecision.DismissedNoFinancialChange, null, "Reviewed the explanations; dismissing without a financial change."));
        SetCurrentUser(tutor, UserRole.Tutor);
        await Assert.ThrowsAsync<ConflictException>(() => SendAsync(command with { SubmissionId = Guid.NewGuid() }));
        (await SendAsync(command)).Id.Should().Be(command.SubmissionId);
    }

    [Fact]
    public async Task EvidenceCanAttachOnlyToOwnResponseInSameDispute_AndConcurrentRetriesStoreOneExplanation()
    {
        var (id, student, tutor, _) = await ArrangeDispute();
        SetCurrentUser(tutor, UserRole.Tutor);
        var command = new SubmitDisputeResponseCommand(id, Guid.NewGuid(), "The lesson happened at the agreed time, with supporting evidence.");
        var results = await Task.WhenAll(SendAsync(command), SendAsync(command));
        results.Select(x => x.Id).Distinct().Should().ContainSingle();
        (await Db.DisputeResponses.CountAsync(x => x.DisputeId == id)).Should().Be(1);
        var file = new UploadDisputeEvidenceCommand(id, "proof.txt", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Lesson evidence")), 15, command.SubmissionId);
        var evidence = await SendAsync(file);
        evidence.ResponseId.Should().Be(command.SubmissionId);
        SetCurrentUser(student, UserRole.Student);
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(file));
        var own = await SendAsync(command with { SubmissionId = Guid.NewGuid(), Content = "The student also has additional information to provide." });
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(file with { ResponseId = Guid.NewGuid() }));
        (await SendAsync(new GetMyDisputesQuery())).Single(x => x.Id == id).Evidences.Single().ResponseId.Should().Be(command.SubmissionId);
        own.AuthorUserId.Should().Be(student);
    }

    [Fact]
    public async Task HttpEndpoint_BindsTextAndOptionalEvidenceResponseId_AndDerivesAuthorFromAuthentication()
    {
        var (id, _, tutor, _) = await ArrangeDispute();
        SetCurrentUser(tutor, UserRole.Tutor);
        var user = await Db.Users.FirstAsync(x => x.Id == tutor);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user));
        var submissionId = Guid.NewGuid();
        var response = await client.PostAsJsonAsync($"/api/v1/disputes/{id}/responses", new { submissionId, content = "My written explanation, submitted without a required attachment.", authorUserId = Guid.NewGuid() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("authorUserId").GetGuid().Should().Be(tutor);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(submissionId.ToString()), "responseId");
        form.Add(new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }), "file", "proof.png");
        var upload = await client.PostAsync($"/api/v1/disputes/{id}/evidence", form);
        upload.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Db.DisputeEvidences.AsNoTracking().SingleAsync(x => x.DisputeId == id)).ResponseId.Should().Be(submissionId);
    }

    [Fact]
    public async Task ReusingSubmissionIdAcrossTwoDifferentDisputes_ReturnsConflict()
    {
        var (dispute1, _, tutor1, _) = await ArrangeDispute();
        var (dispute2, _, tutor2, _) = await ArrangeDispute();
        var sharedSubmissionId = Guid.NewGuid();

        var scopeFactory = Factory.Services.GetRequiredService<IServiceScopeFactory>();

        async Task<bool> TrySubmitAsync(Guid disputeId, Guid authorId, string content)
        {
            using var scope = scopeFactory.CreateScope();
            var actor = new TestCurrentUserService();
            actor.Set(authorId, UserRole.Tutor);
            var handler = new SubmitDisputeResponseCommandHandler(
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Persistence.IAppDbContext>(),
                actor,
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Time.IClock>(),
                scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Concurrency.ITransactionLock>());
            try
            {
                await handler.Handle(new SubmitDisputeResponseCommand(disputeId, sharedSubmissionId, content), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            TrySubmitAsync(dispute1, tutor1, "Tutor 1 explanation on dispute one with enough detail."),
            TrySubmitAsync(dispute2, tutor2, "Tutor 2 explanation on dispute two with enough detail."));

        outcomes.Count(x => x).Should().Be(1);
        outcomes.Count(x => !x).Should().Be(1);
        (await Db.DisputeResponses.AsNoTracking().CountAsync(r => r.Id == sharedSubmissionId)).Should().Be(1);
    }
}

public class DisputeCompletionRegressionTests : IntegrationTestBase
{
    public DisputeCompletionRegressionTests(IntegrationWebApplicationFactory factory) : base(factory) { }
    [Theory]
    [InlineData(DisputeResolutionDecision.TutorWinsReleaseEarning)]
    [InlineData(DisputeResolutionDecision.StudentWinsFullRefund)]
    [InlineData(DisputeResolutionDecision.StudentWinsPartialRefund)]
    public async Task LastDisputeResolution_CompletesFullyResolvedEnrollment(DisputeResolutionDecision decision)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString).Options;
        var seed = Db;
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(seed);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(seed, tutor, admin.Id);
        var now = DateTime.UtcNow;
        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = student.Id, TutorProfileId = tutor.Id, SubjectId = service.SubjectId, ServiceId = service.Id, TotalPrice = 200_000, TotalSessions = 2, SessionDurationMinutes = 60, CreatedAt = now };
        booking.MarkPaid(now);
        var enrollment = new Enrollment { Id = Guid.NewGuid(), BookingId = booking.Id, Booking = booking, StudentProfileId = student.Id, TutorProfileId = tutor.Id, SubjectId = service.SubjectId, ServiceId = service.Id, TotalPrice = 200_000, TotalSessions = 2, SessionDurationMinutes = 60, PlatformFeeRate = 0.1m, CreatedAt = now };
        enrollment.Activate();
        var first = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1, SessionPrice = 100_000 };
        first.Schedule(now.AddDays(-2), now.AddDays(-2).AddHours(1)); first.Complete(now.AddDays(-2).AddHours(14));
        var last = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 2, SessionPrice = 100_000 };
        last.Schedule(now.AddHours(-3), now.AddHours(-2)); last.TryStartGracePeriod(now.AddHours(-2), TimeSpan.FromHours(12));
        last.ReportIssue(studentUser.Id, "Other", "Audit issue", now.AddHours(-1));
        enrollment.Sessions.Add(first); enrollment.Sessions.Add(last); enrollment.RecordCompletedSession(first.Id);
        seed.Enrollments.Add(enrollment);
        var dispute = new Dispute { Id = Guid.NewGuid(), SessionId = last.Id, InitiatorUserId = studentUser.Id, RespondentUserId = tutor.UserId, Reason = DisputeReason.Other, Description = "Audit issue", CreatedAt = now };
        dispute.SetFinancialHold(100_000, FinancialHoldType.EscrowHold, FinancialHoldStatus.Active, now);
        dispute.Evidences.Add(new DisputeEvidence { Id = Guid.NewGuid(), DisputeId = dispute.Id, UploadedByUserId = studentUser.Id, FileName = "audit.pdf", FileUrl = "audit-evidence", ContentType = "application/pdf", FileSizeBytes = 100, CreatedAt = now });
        seed.Disputes.Add(dispute);
        var wallet = await seed.Wallets.SingleAsync(w => w.TutorProfileId == tutor.Id); wallet.CreditPending(100_000, now);
        await seed.SaveChangesAsync();

        await using var requestContext = new AppDbContext(options);
        var user = new TestCurrentUserService();
        user.Set(admin.Id, UserRole.Admin);
        var transactionLock = Scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var handler = new AdminResolveDisputeCommandHandler(new RecordingEmailSender().CreateService(requestContext), requestContext, new SystemClock(), new Mock<IAuditLogService>().Object, user, new TutorHub.Application.Features.StudentWallets.Services.StudentWalletService(requestContext, transactionLock), transactionLock);
        await handler.Handle(new AdminResolveDisputeCommand(dispute.Id, decision, decision == DisputeResolutionDecision.StudentWinsPartialRefund ? 50_000m : null, "Audit resolution"), CancellationToken.None);

        await using var verify = new AppDbContext(options);
        var persisted = await verify.Enrollments.Include(e => e.Sessions).SingleAsync(e => e.Id == enrollment.Id);
        Assert.All(persisted.Sessions, s => Assert.Equal(SessionStatus.Completed, s.Status));
        Assert.Equal(EnrollmentStatus.Completed, persisted.Status);
        Assert.Equal(2, persisted.CompletedSessions);
    }

    [Fact]
    public async Task NonFinalDisputeResolution_KeepsMultiSessionEnrollmentActiveUntilRemainingSessionsFinish()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString).Options;
        var seed = Db;
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(seed);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(seed, tutor, admin.Id);
        var now = DateTime.UtcNow;

        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = student.Id, TutorProfileId = tutor.Id, SubjectId = service.SubjectId, ServiceId = service.Id, TotalPrice = 200_000, TotalSessions = 2, SessionDurationMinutes = 60, CreatedAt = now };
        booking.MarkPaid(now);
        var enrollment = new Enrollment { Id = Guid.NewGuid(), BookingId = booking.Id, Booking = booking, StudentProfileId = student.Id, TutorProfileId = tutor.Id, SubjectId = service.SubjectId, ServiceId = service.Id, TotalPrice = 200_000, TotalSessions = 2, SessionDurationMinutes = 60, PlatformFeeRate = 0.1m, CreatedAt = now };
        enrollment.Activate();

        var first = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 1, SessionPrice = 100_000 };
        first.Schedule(now.AddHours(-3), now.AddHours(-2));
        first.TryStartGracePeriod(now.AddHours(-2), TimeSpan.FromHours(12));
        first.ReportIssue(studentUser.Id, "Other", "First session issue", now.AddHours(-1));

        var second = new Session { Id = Guid.NewGuid(), EnrollmentId = enrollment.Id, SessionNumber = 2, SessionPrice = 100_000 };
        second.Schedule(now.AddDays(2), now.AddDays(2).AddHours(1));

        enrollment.Sessions.Add(first);
        enrollment.Sessions.Add(second);
        seed.Enrollments.Add(enrollment);

        var dispute = new Dispute { Id = Guid.NewGuid(), SessionId = first.Id, InitiatorUserId = studentUser.Id, RespondentUserId = tutor.UserId, Reason = DisputeReason.Other, Description = "First session issue", CreatedAt = now };
        dispute.SetFinancialHold(100_000, FinancialHoldType.EscrowHold, FinancialHoldStatus.Active, now);
        dispute.Evidences.Add(new DisputeEvidence { Id = Guid.NewGuid(), DisputeId = dispute.Id, UploadedByUserId = studentUser.Id, FileName = "proof.pdf", FileUrl = "proof", ContentType = "application/pdf", FileSizeBytes = 100, CreatedAt = now });
        seed.Disputes.Add(dispute);

        var wallet = await seed.Wallets.SingleAsync(w => w.TutorProfileId == tutor.Id);
        wallet.CreditPending(200_000, now);
        await seed.SaveChangesAsync();

        await using var requestContext = new AppDbContext(options);
        var user = new TestCurrentUserService();
        user.Set(admin.Id, UserRole.Admin);
        var transactionLock = Scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var handler = new AdminResolveDisputeCommandHandler(
            new RecordingEmailSender().CreateService(requestContext),
            requestContext,
            new SystemClock(),
            new Mock<IAuditLogService>().Object,
            user,
            new StudentWalletService(requestContext, transactionLock), transactionLock);

        await handler.Handle(
            new AdminResolveDisputeCommand(dispute.Id, DisputeResolutionDecision.StudentWinsFullRefund, null, "Refund session 1 while session 2 stays scheduled."),
            CancellationToken.None);

        await using var verify = new AppDbContext(options);
        var persisted = await verify.Enrollments.Include(e => e.Sessions).SingleAsync(e => e.Id == enrollment.Id);
        Assert.Equal(EnrollmentStatus.Active, persisted.Status);
        Assert.Equal(1, persisted.CompletedSessions);
        Assert.Equal(SessionStatus.Completed, persisted.Sessions.Single(s => s.SessionNumber == 1).Status);
        Assert.Equal(SessionStatus.Scheduled, persisted.Sessions.Single(s => s.SessionNumber == 2).Status);
    }
}

/// <summary>
/// M9 regression: a dispute is a post-delivery mechanism and must be rejected
/// while the session has not yet taken place.
/// </summary>
public class FutureSessionDisputeRejectionTests : IntegrationTestBase
{
    public FutureSessionDisputeRejectionTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private async Task<(Guid StudentUserId, Session Session)> SetupFutureSessionAsync()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);

        var dto = await SendAsync(new CreateBookingCommand(service.Id));

        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == dto.Id);

        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        var session = await Db.Sessions
            .Include(s => s.Enrollment)
            .FirstAsync(s => s.EnrollmentId == enrollment.Id && s.SessionNumber == 1);

        // Future session: has not taken place yet.
        session.Schedule(DateTime.UtcNow.AddHours(2), DateTime.UtcNow.AddHours(3));
        await Db.SaveChangesAsync();

        return (studentUser.Id, session);
    }

    [Fact]
    public async Task CreateDispute_OnFutureSession_IsRejected()
    {
        var (studentUserId, session) = await SetupFutureSessionAsync();

        var act = () => SendAsync(new CreateDisputeCommand(
            SessionId: session.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "Filing early before the session has actually taken place."));

        await act.Should().ThrowAsync<BadRequestException>();
    }
}
