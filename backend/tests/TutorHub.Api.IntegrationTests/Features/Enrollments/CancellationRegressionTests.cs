using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.CreateDispute;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Application.Features.Enrollments.AdminCancelEnrollment;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Sessions.CancelSession;
using TutorHub.Application.Features.Sessions.Payouts;
using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Lesson 6.2 regression tests verifying cancellation concurrency, lock ordering,
/// pro-rata refund conservation, minimum notice, reason boundaries, ghost reminder
/// suppression, rollback atomicity, soft-delete DTO safety, and single notification delivery.
/// </summary>
public class CancellationRegressionTests : IntegrationTestBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public CancellationRegressionTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    private sealed record ActiveEnrollmentFixture(
        User StudentUser,
        StudentProfile StudentProfile,
        User TutorUser,
        TutorProfile TutorProfile,
        User AdminUser,
        Service Service,
        Booking Booking,
        Enrollment Enrollment);

    private async Task<ActiveEnrollmentFixture> SetupActiveEnrollmentAsync(decimal studentInitialBalance = 0m)
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        if (studentInitialBalance > 0m)
        {
            var now = DateTime.UtcNow;
            var studentWallet = new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = studentUser.Id,
                StudentProfileId = student.Id,
                CreatedAt = now,
                UpdatedAt = now
            };
            studentWallet.CreditAvailable(studentInitialBalance, now);
            Db.Wallets.Add(studentWallet);
            await Db.SaveChangesAsync();
        }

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
        Db.ChangeTracker.Clear();

        return new ActiveEnrollmentFixture(studentUser, student, tutorUser, tutor, admin, service, booking, enrollment);
    }

    private HttpClient CreateAuthenticatedClient(User user)
    {
        SetCurrentUser(user.Id, user.Role);
        var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(user));
        return client;
    }

    [Fact]
    public async Task Concurrent_CancelSession_And_CancelEnrollment_NeverDoubleRefunds()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);

        using var studentClient1 = CreateAuthenticatedClient(fx.StudentUser);
        using var studentClient2 = CreateAuthenticatedClient(fx.StudentUser);

        var sessionCancelTask = studentClient1.PostAsJsonAsync(
            $"/api/v1/sessions/{session1.Id}/cancel",
            new { reason = "Cancelling first session concurrently" });
        var enrollmentCancelTask = studentClient2.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel",
            new { reason = "Cancelling whole enrollment concurrently" });

        var responses = await Task.WhenAll(sessionCancelTask, enrollmentCancelTask);

        responses[1].StatusCode.Should().Be(HttpStatusCode.OK);
        responses[0].StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);

        var enrollment = await Db.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .SingleAsync(e => e.Id == fx.Enrollment.Id);
        enrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
        enrollment.Sessions.Should().OnlyContain(s => s.Status == SessionStatus.Cancelled);

        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        refunds.Sum(r => r.Amount).Should().Be(900_000m);

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(900_000m);
    }

    [Fact]
    public async Task Concurrent_StudentCancelEnrollment_OnlyOneSucceeds_RefundsOnce()
    {
        var fx = await SetupActiveEnrollmentAsync();
        using var client1 = CreateAuthenticatedClient(fx.StudentUser);
        using var client2 = CreateAuthenticatedClient(fx.StudentUser);

        var url = $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel";
        var responses = await Task.WhenAll(
            client1.PostAsJsonAsync(url, new { reason = "Student cancelling enrollment concurrently" }),
            client2.PostAsJsonAsync(url, new { reason = "Student cancelling enrollment concurrently" }));

        responses.Select(r => r.StatusCode).Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        refunds.Should().ContainSingle().Which.Amount.Should().Be(900_000m);

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(900_000m);
    }

    [Fact]
    public async Task CancelOneSession_ThenCancelEnrollment_RefundsExactProRataRemainder()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);

        SetCurrentUser(fx.StudentUser.Id, UserRole.Student);
        await SendAsync(new CancelSessionCommand(session1.Id, "Cannot attend first session"));
        await SendAsync(new CancelEnrollmentCommand(fx.Enrollment.Id, "Stopping remaining course sessions"));

        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .OrderBy(t => t.CreatedAt)
            .ToListAsync();
        refunds.Should().HaveCount(2);
        refunds.Select(r => r.Amount).Should().BeEquivalentTo(new[] { 300_000m, 600_000m });

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(900_000m);

        var sessionRefundLedger = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.WalletId == studentWallet.Id && wt.ReferenceId == session1.Id && wt.Type == WalletTransactionType.RefundCredit);
        sessionRefundLedger.ReferenceType.Should().Be("SessionCancellation");
        sessionRefundLedger.Description.Should().Be("Hoàn tiền hủy buổi #1");
        sessionRefundLedger.Reason.Should().Be("Cannot attend first session");
        sessionRefundLedger.DisputeId.Should().BeNull();
        sessionRefundLedger.WithdrawalId.Should().BeNull();
        sessionRefundLedger.CreatedByUserId.Should().BeNull();
        sessionRefundLedger.BalanceBefore.Should().Be(0m);
        sessionRefundLedger.BalanceAfter.Should().Be(300_000m);
    }

    [Fact]
    public async Task CancelAllIndividualSessions_KeepsEnrollmentActive_ThenCancelEnrollmentWithZeroRefund()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var sessions = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == fx.Enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        SetCurrentUser(fx.StudentUser.Id, UserRole.Student);
        foreach (var session in sessions)
        {
            await SendAsync(new CancelSessionCommand(session.Id, $"Cancelling session {session.SessionNumber}"));
        }

        var enrollmentBeforeCancel = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id);
        enrollmentBeforeCancel.Status.Should().Be(EnrollmentStatus.Active);

        var result = await SendAsync(new CancelEnrollmentCommand(fx.Enrollment.Id, "Closing enrollment after cancelling all sessions"));
        result.Status.Should().Be(EnrollmentStatus.Cancelled);

        var refunds = await Db.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        refunds.Should().HaveCount(3);
        refunds.Sum(r => r.Amount).Should().Be(900_000m);

        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        studentWallet.AvailableBalance.Should().Be(900_000m);
        tutorWallet.PendingBalance.Should().Be(0m);
    }

    [Theory]
    [InlineData("CancelSession")]
    [InlineData("TutorCannotContinue")]
    public async Task Concurrent_PayBookingFromWallet_And_Cancellation_SameWallets_NoDeadlock_ConservesBalances(string mode)
    {
        var fx = await SetupActiveEnrollmentAsync(studentInitialBalance: 2_000_000m);

        // Create a second Holding booking for the exact same Student & Tutor to force
        // PayBookingFromWallet (Student -> Tutor flow) and Cancellation (Tutor -> Student flow)
        // to contend on the exact same two Wallet rows concurrently.
        var secondService = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = fx.TutorProfile.Id,
            SubjectId = fx.Service.SubjectId,
            Title = $"Second Service {Guid.NewGuid():N}",
            Description = "Concurrent lock ordering verification service",
            Price = 900_000m,
            TotalSessions = 3,
            SessionDurationMinutes = 60,
            CreatedAt = DateTime.UtcNow
        };
        secondService.Publish();
        Db.Services.Add(secondService);
        await Db.SaveChangesAsync();

        SetCurrentUser(fx.StudentUser.Id, UserRole.Student);
        var booking2 = await SendAsync(new CreateBookingCommand(secondService.Id));
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);

        if (mode == "CancelSession")
        {
            using var payClient = CreateAuthenticatedClient(fx.StudentUser);
            payClient.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var cancelClient = CreateAuthenticatedClient(fx.StudentUser);

            var responses = await Task.WhenAll(
                payClient.PostAsync($"/api/v1/payments/{booking2.Id}/wallet", null),
                cancelClient.PostAsJsonAsync(
                    $"/api/v1/sessions/{session1.Id}/cancel",
                    new { reason = "Student cancelling session during concurrent payment" }));

            responses[0].StatusCode.Should().Be(HttpStatusCode.OK);
            responses[1].StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else
        {
            // Two distinct actors (Student paying B2 vs Tutor discontinuing E1) running concurrently
            // on two independent DI scopes & PostgreSQL connections.
            var payTask = Task.Run(async () =>
            {
                using var payScope = Factory.Services.CreateScope();
                var sp = payScope.ServiceProvider;
                var studentActor = new TestCurrentUserService();
                studentActor.Set(fx.StudentUser.Id, UserRole.Student);
                var handler = new PayBookingFromWalletCommandHandler(
                    new RecordingEmailSender().CreateService(sp.GetRequiredService<AppDbContext>()),
                    sp.GetRequiredService<AppDbContext>(),
                    sp.GetRequiredService<IClock>(),
                    studentActor,
                    sp.GetRequiredService<IEnrollmentActivationService>(),
                    sp.GetRequiredService<ILogger<PayBookingFromWalletCommandHandler>>(),
                    sp.GetRequiredService<ITransactionLock>());
                await handler.Handle(new PayBookingFromWalletCommand(booking2.Id), CancellationToken.None);
            });

            var tutorCancelTask = Task.Run(async () =>
            {
                using var cancelScope = Factory.Services.CreateScope();
                var sp = cancelScope.ServiceProvider;
                var tutorActor = new TestCurrentUserService();
                tutorActor.Set(fx.TutorUser.Id, UserRole.Tutor);
                var handler = new TutorCannotContinueCommandHandler(
                    tutorActor,
                    sp.GetRequiredService<IEnrollmentCancellationService>());
                await handler.Handle(
                    new TutorCannotContinueCommand(fx.Enrollment.Id, "Tutor cannot continue during concurrent payment"),
                    CancellationToken.None);
            });

            await Task.WhenAll(payTask, tutorCancelTask);
        }

        var expectedRefund = mode == "TutorCannotContinue" ? 900_000m : 300_000m;
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);

        studentWallet.AvailableBalance.Should().Be(2_000_000m - 900_000m + expectedRefund);
        tutorWallet.PendingBalance.Should().Be(900_000m + 900_000m - expectedRefund);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Tutor)]
    [InlineData(UserRole.Admin)]
    public async Task HttpEndpoints_WhenScheduledSessionAlreadyStarted_Return409Conflict_Not500(UserRole actor)
    {
        var fx = await SetupActiveEnrollmentAsync();
        var now = DateTime.UtcNow;
        var startedSession = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);
        startedSession.Schedule(now.AddMinutes(-30), now.AddMinutes(30));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var (user, url) = actor switch
        {
            UserRole.Student => (fx.StudentUser, $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel"),
            UserRole.Tutor => (fx.TutorUser, $"/api/v1/enrollments/{fx.Enrollment.Id}/tutor-cannot-continue"),
            UserRole.Admin => (fx.AdminUser, $"/api/v1/admin/enrollments/{fx.Enrollment.Id}/cancel"),
            _ => throw new ArgumentOutOfRangeException(nameof(actor))
        };

        using var client = CreateAuthenticatedClient(user);
        var response = await client.PostAsJsonAsync(url, new { reason = "Attempting cancel after session started" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var enrollmentAfter = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id);
        enrollmentAfter.Status.Should().Be(EnrollmentStatus.Active);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id)).PendingBalance.Should().Be(900_000m);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)).Should().Be(0);
    }

    [Fact]
    public async Task MinimumNotice_StudentEnrollmentCancelInside2h_Returns400_WhileTutorAndAdminSucceed()
    {
        // 1. Student blocked with 400; Tutor succeeds with 200 on same enrollment
        var fx1 = await SetupActiveEnrollmentAsync();
        var soonStart = DateTime.UtcNow.AddHours(1);
        var session1 = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fx1.Enrollment.Id && s.SessionNumber == 1);
        session1.Schedule(soonStart, soonStart.AddHours(1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var studentClient = CreateAuthenticatedClient(fx1.StudentUser);
        var studentResp = await studentClient.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx1.Enrollment.Id}/cancel",
            new { reason = "Student trying to bypass 2h notice window" });
        studentResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx1.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);

        using var tutorClient = CreateAuthenticatedClient(fx1.TutorUser);
        var tutorResp = await tutorClient.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx1.Enrollment.Id}/tutor-cannot-continue",
            new { reason = "Emergency medical reason for tutor" });
        tutorResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx1.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Cancelled);

        // 2. Admin also bypasses minimum notice with 200
        var fx2 = await SetupActiveEnrollmentAsync();
        var session2 = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fx2.Enrollment.Id && s.SessionNumber == 1);
        session2.Schedule(soonStart, soonStart.AddHours(1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var adminClient = CreateAuthenticatedClient(fx2.AdminUser);
        var adminResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/enrollments/{fx2.Enrollment.Id}/cancel",
            new { reason = "Admin intervention inside notice window" });
        adminResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx2.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Cancelled);
    }

    [Fact]
    public async Task CancelEnrollment_WhenSessionAwaitingPayoutOrActiveDispute_Returns409AndLeavesStateUntouched()
    {
        // Case A: AwaitingPayout
        var fxPayout = await SetupActiveEnrollmentAsync();
        var sessionAwaiting = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fxPayout.Enrollment.Id && s.SessionNumber == 1);
        sessionAwaiting.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        sessionAwaiting.TryStartGracePeriod(DateTime.UtcNow, TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var studentClient1 = CreateAuthenticatedClient(fxPayout.StudentUser);
        var payoutResp = await studentClient1.PostAsJsonAsync(
            $"/api/v1/enrollments/{fxPayout.Enrollment.Id}/cancel",
            new { reason = "Trying to cancel during grace period" });
        payoutResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Case B: Active Dispute (even on a Completed session — unified guard across all 3 actors)
        var fxDispute = await SetupActiveEnrollmentAsync();
        var disputedSession = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fxDispute.Enrollment.Id && s.SessionNumber == 1);
        disputedSession.Schedule(DateTime.UtcNow.AddHours(-5), DateTime.UtcNow.AddHours(-4));
        disputedSession.Complete(DateTime.UtcNow.AddHours(-3));

        var dispute = new Dispute
        {
            Id = Guid.NewGuid(),
            SessionId = disputedSession.Id,
            InitiatorUserId = fxDispute.StudentUser.Id,
            RespondentUserId = fxDispute.TutorUser.Id,
            Reason = DisputeReason.Other,
            Description = "Session dispute still open",
            CreatedAt = DateTime.UtcNow
        };
        Db.Disputes.Add(dispute);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var studentClient2 = CreateAuthenticatedClient(fxDispute.StudentUser);
        (await studentClient2.PostAsJsonAsync($"/api/v1/enrollments/{fxDispute.Enrollment.Id}/cancel", new { reason = "Student cancel with open dispute" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var tutorClient = CreateAuthenticatedClient(fxDispute.TutorUser);
        (await tutorClient.PostAsJsonAsync($"/api/v1/enrollments/{fxDispute.Enrollment.Id}/tutor-cannot-continue", new { reason = "Tutor cancel with open dispute" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var adminClient = CreateAuthenticatedClient(fxDispute.AdminUser);
        (await adminClient.PostAsJsonAsync($"/api/v1/admin/enrollments/{fxDispute.Enrollment.Id}/cancel", new { reason = "Admin cancel with open dispute" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fxDispute.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fxDispute.TutorUser.Id)).PendingBalance.Should().Be(900_000m);
    }

    [Fact]
    public async Task HttpEndpoints_ReasonBoundaries_And500CharReasonDoesNotOverflowDescription()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);

        using var client = CreateAuthenticatedClient(fx.StudentUser);

        // Invalid boundaries (4 chars, whitespace-padded 4 chars, 501 chars)
        foreach (var badReason in new[] { "abcd", "   abcd   ", new string('z', 501) })
        {
            (await client.PostAsJsonAsync($"/api/v1/sessions/{session1.Id}/cancel", new { reason = badReason }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.PostAsJsonAsync($"/api/v1/enrollments/{fx.Enrollment.Id}/cancel", new { reason = badReason }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // Exact 500-char reason with surrounding spaces must succeed on Session cancel (no varchar(500) overflow!)
        var reason500 = new string('s', 500);
        var sessionResp = await client.PostAsJsonAsync(
            $"/api/v1/sessions/{session1.Id}/cancel",
            new { reason = $"  {reason500}  " });
        sessionResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var updatedSession = await Db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session1.Id);
        updatedSession.ResolutionNotes.Should().Be(reason500);

        // Exact 500-char reason with surrounding spaces must succeed on Enrollment cancel
        var enrollmentReason500 = new string('e', 500);
        var enrollmentResp = await client.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel",
            new { reason = $"  {enrollmentReason500}  " });
        enrollmentResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var updatedEnrollment = await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id);
        updatedEnrollment.CancellationReason.Should().Be(enrollmentReason500);

        var studentWalletTx = await Db.WalletTransactions.AsNoTracking()
            .Where(t => t.ReferenceId == fx.Enrollment.Id && t.Type == WalletTransactionType.RefundCredit)
            .SingleAsync();
        studentWalletTx.Reason.Should().Be(enrollmentReason500);
        studentWalletTx.Description!.Length.Should().BeLessThanOrEqualTo(500);

        var auditLog = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityId == fx.Enrollment.Id.ToString() && a.Action == "ENROLLMENT_CANCELLED")
            .SingleAsync();
        auditLog.NewValuesJson.Should().Contain(enrollmentReason500);

        // Exact 5-char lower boundary passes
        var fxMin = await SetupActiveEnrollmentAsync();
        using var minClient = CreateAuthenticatedClient(fxMin.StudentUser);
        (await minClient.PostAsJsonAsync($"/api/v1/enrollments/{fxMin.Enrollment.Id}/cancel", new { reason = "  abcde  " }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TutorCannotContinue_BatchCancelsPendingReminders()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var sessions = await Db.Sessions
            .Where(s => s.EnrollmentId == fx.Enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        SetCurrentUser(fx.TutorUser.Id, UserRole.Tutor);
        var now = DateTime.UtcNow;
        var items = sessions.Select((s, i) =>
        {
            var start = now.AddDays(2 + i);
            return new SessionScheduleItem(s.Id, start, start.AddMinutes(fx.Enrollment.SessionDurationMinutes));
        }).ToList();
        await SendAsync(new ScheduleSessionsBatchCommand(items));
        var reminders = Db.Reminders.AsNoTracking().Where(r => r.Session.EnrollmentId == fx.Enrollment.Id);
        (await reminders.CountAsync(r => r.Status == ReminderStatus.Pending)).Should().Be(sessions.Count);

        await SendAsync(new TutorCannotContinueCommand(fx.Enrollment.Id, "Tutor relocating abroad"));

        (await reminders.ToListAsync()).Should().HaveCount(sessions.Count)
            .And.OnlyContain(r => r.Status == ReminderStatus.Cancelled);

        var ghostNotifications = await Db.Notifications.AsNoTracking()
            .CountAsync(n => (n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id)
                && n.Type == NotificationTypes.SessionReminderDue);
        ghostNotifications.Should().Be(0);
    }

    [Fact]
    public async Task RollbackIntegrity_WhenEscrowInsufficient_LeavesBalancesLedgerAuditAndNotificationsUnchanged()
    {
        var fx = await SetupActiveEnrollmentAsync();

        // Force an escrow shortfall to trigger a failure mid-transaction after Enrollment.Cancel() mutates tracked state
        await Db.Wallets
            .Where(w => w.UserId == fx.TutorUser.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.PendingBalance, 100_000m));
        Db.ChangeTracker.Clear();

        var walletTxBefore = await Db.WalletTransactions.AsNoTracking().CountAsync();
        var txBefore = await Db.Transactions.AsNoTracking().CountAsync();
        var auditBefore = await Db.AuditLogs.AsNoTracking().CountAsync();
        var notificationsBefore = await Db.Notifications.AsNoTracking().CountAsync();

        using var client = CreateAuthenticatedClient(fx.StudentUser);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel",
            new { reason = "Testing atomic rollback on escrow shortfall" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);
        (await Db.Sessions.AsNoTracking().CountAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.Status == SessionStatus.Cancelled)).Should().Be(0);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id)).PendingBalance.Should().Be(100_000m);
        (await Db.Wallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == fx.StudentUser.Id)).Should().BeNull();

        (await Db.WalletTransactions.AsNoTracking().CountAsync()).Should().Be(walletTxBefore);
        (await Db.Transactions.AsNoTracking().CountAsync()).Should().Be(txBefore);
        (await Db.AuditLogs.AsNoTracking().CountAsync()).Should().Be(auditBefore);
        (await Db.Notifications.AsNoTracking().CountAsync()).Should().Be(notificationsBefore);
    }

    [Fact]
    public async Task SoftDeletedSubjectAndService_CancelEnrollment_RefundsAndReturnsNullSafeDto()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var now = DateTime.UtcNow;

        var service = await Db.Services.SingleAsync(s => s.Id == fx.Service.Id);
        service.SoftDelete(fx.AdminUser.Id, now);
        var subject = await Db.Subjects.SingleAsync(s => s.Id == fx.Service.SubjectId);
        subject.SoftDelete(fx.AdminUser.Id, now);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        using var client = CreateAuthenticatedClient(fx.StudentUser);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/enrollments/{fx.Enrollment.Id}/cancel",
            new { reason = "Cancelling after subject and service soft-delete" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<ApiResponse<EnrollmentDto>>(JsonOptions);
        body.Should().NotBeNull();
        body!.Success.Should().BeTrue();
        body.Data.Should().NotBeNull();
        body.Data!.Status.Should().Be(EnrollmentStatus.Cancelled);
        body.Data.SubjectName.Should().Be(string.Empty);

        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        studentWallet.AvailableBalance.Should().Be(900_000m);
    }

    [Fact]
    public async Task InstantWalletRefund_DeliversSingleCompletedNotificationAndEmail()
    {
        var fx = await SetupActiveEnrollmentAsync();

        SetCurrentUser(fx.StudentUser.Id, UserRole.Student);
        await SendAsync(new CancelEnrollmentCommand(fx.Enrollment.Id, "Testing single notification for instant refund"));

        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund);

        refundTx.SettlementRequired.Should().BeFalse();

        var studentNotifications = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == fx.StudentUser.Id &&
                (n.Type == NotificationTypes.RefundCreated || n.Type == NotificationTypes.RefundCompleted))
            .ToListAsync();
        studentNotifications.Should().ContainSingle()
            .Which.Type.Should().Be(NotificationTypes.RefundCompleted);

        var id = studentNotifications.Single().Id;
        Emails.Sent.Should().ContainSingle(e => e.ToEmail == fx.StudentUser.Email && e.CorrelationId == $"email:{id}");
    }

    [Theory]
    [InlineData(CancelledBy.Student, "EnrollmentCancellation", "ENROLLMENT_CANCELLED",
        "Hoàn học phí tạm giữ khi học viên hủy khóa học", "Hoàn tiền hủy khóa học", "Student-cancelled enrollment refund")]
    [InlineData(CancelledBy.Tutor, "TutorCannotContinueCancellation", "ENROLLMENT_TUTOR_CANNOT_CONTINUE",
        "Hoàn học phí tạm giữ do gia sư ngừng giảng dạy", "Hoàn tiền do gia sư không thể tiếp tục", "Tutor-cannot-continue enrollment refund")]
    [InlineData(CancelledBy.Admin, "AdminEnrollmentCancellation", "ENROLLMENT_ADMIN_CANCELLED",
        "Admin hoàn học phí tạm giữ khi hủy khóa học", "Admin hủy khóa học — hoàn học phí", "Admin-cancelled enrollment refund")]
    public async Task AllThreeCancellationFlows_PreserveAuditActionLedgerMetadataAndTransactionDescription(
        CancelledBy actor,
        string expectedRefType,
        string expectedAuditAction,
        string expectedEscrowDesc,
        string expectedStudentRefundDesc,
        string expectedTxDesc)
    {
        var fx = await SetupActiveEnrollmentAsync();
        var reason = $"Verified {actor} cancellation flow";

        EnrollmentDto result;
        Guid actorUserId;
        switch (actor)
        {
            case CancelledBy.Student:
                actorUserId = fx.StudentUser.Id;
                result = await SendAsAsync(actorUserId, UserRole.Student, new CancelEnrollmentCommand(fx.Enrollment.Id, reason));
                break;
            case CancelledBy.Tutor:
                actorUserId = fx.TutorUser.Id;
                result = await SendAsAsync(actorUserId, UserRole.Tutor, new TutorCannotContinueCommand(fx.Enrollment.Id, reason));
                break;
            case CancelledBy.Admin:
                actorUserId = fx.AdminUser.Id;
                result = await SendAsAsync(actorUserId, UserRole.Admin, new AdminCancelEnrollmentCommand(fx.Enrollment.Id, reason));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(actor));
        }

        result.Status.Should().Be(EnrollmentStatus.Cancelled);

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(900_000m);

        var escrowLedger = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.WalletId == tutorWallet.Id && wt.Type == WalletTransactionType.EscrowReleaseDebit);
        escrowLedger.ReferenceType.Should().Be(expectedRefType);
        escrowLedger.ReferenceId.Should().Be(fx.Enrollment.Id);
        escrowLedger.Description.Should().Be(expectedEscrowDesc);
        escrowLedger.Reason.Should().Be(reason);
        escrowLedger.CreatedByUserId.Should().Be(actorUserId);
        escrowLedger.BalanceBefore.Should().Be(900_000m);
        escrowLedger.BalanceAfter.Should().Be(0m);

        var refundLedger = await Db.WalletTransactions.AsNoTracking()
            .SingleAsync(wt => wt.WalletId == studentWallet.Id && wt.Type == WalletTransactionType.RefundCredit);
        refundLedger.ReferenceType.Should().Be(expectedRefType);
        refundLedger.ReferenceId.Should().Be(fx.Enrollment.Id);
        refundLedger.Description.Should().Be(expectedStudentRefundDesc);
        refundLedger.Reason.Should().Be(reason);
        refundLedger.DisputeId.Should().BeNull();
        refundLedger.CreatedByUserId.Should().BeNull();
        refundLedger.BalanceBefore.Should().Be(0m);
        refundLedger.BalanceAfter.Should().Be(900_000m);

        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Description.Should().Be(expectedTxDesc);
        refundTx.Status.Should().Be(TransactionStatus.Succeeded);
        refundTx.SettlementRequired.Should().BeFalse();

        var audit = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityId == fx.Enrollment.Id.ToString() && a.Action == expectedAuditAction);
        audit.UserId.Should().Be(actorUserId);
    }

    [Fact]
    public async Task AuthorizationAndActorGuards_RejectWrongOwnerNonAdminSystemAndInvalidEnum()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var (otherTutorUser, otherTutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (otherStudentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, otherTutor, fx.AdminUser.Id);

        // 1. Wrong owner: other student cannot cancel student's enrollment; tutor cannot call student cancel.
        var otherStudentEx = await FluentActions.Awaiting(() => SendAsAsync(otherStudentUser.Id, UserRole.Student,
                new CancelEnrollmentCommand(fx.Enrollment.Id, "Unauthorized student")))
            .Should().ThrowAsync<ForbiddenException>();
        otherStudentEx.Which.Errors.Should().Contain(e => e.Contains("not authorized to cancel"));

        await FluentActions.Awaiting(() => SendAsAsync(fx.TutorUser.Id, UserRole.Tutor,
                new CancelEnrollmentCommand(fx.Enrollment.Id, "Tutor calling student cancel")))
            .Should().ThrowAsync<ForbiddenException>();

        // 2. Wrong owner: other tutor or student cannot call TutorCannotContinue.
        var otherTutorEx = await FluentActions.Awaiting(() => SendAsAsync(otherTutorUser.Id, UserRole.Tutor,
                new TutorCannotContinueCommand(fx.Enrollment.Id, "Unauthorized tutor")))
            .Should().ThrowAsync<ForbiddenException>();
        otherTutorEx.Which.Errors.Should().Contain(e => e.Contains("assigned tutor"));

        await FluentActions.Awaiting(() => SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                new TutorCannotContinueCommand(fx.Enrollment.Id, "Student calling tutor cancel")))
            .Should().ThrowAsync<ForbiddenException>();

        // 3. Wrong role: Student/Tutor cannot call AdminCancelEnrollment (handler OR direct service before IgnoreQueryFilters).
        var studentAdminEx = await FluentActions.Awaiting(() => SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                new AdminCancelEnrollmentCommand(fx.Enrollment.Id, "Student trying admin cancel")))
            .Should().ThrowAsync<ForbiddenException>();
        studentAdminEx.Which.Errors.Should().Contain(e => e.Contains("administrators"));

        using (var directScope = Factory.Services.CreateScope())
        {
            directScope.ServiceProvider.GetRequiredService<TestCurrentUserService>()
                .Set(fx.StudentUser.Id, UserRole.Student);
            var svc = directScope.ServiceProvider.GetRequiredService<IEnrollmentCancellationService>();

            await FluentActions.Awaiting(() => svc.CancelAsync(
                    new EnrollmentCancellationRequest(fx.Enrollment.Id, fx.StudentUser.Id, CancelledBy.Admin, "Direct service bypass attempt"),
                    CancellationToken.None))
                .Should().ThrowAsync<ForbiddenException>();

            // 4. System and undefined enum values must never enter any privileged or valid cancellation branch.
            await FluentActions.Awaiting(() => svc.CancelAsync(
                    new EnrollmentCancellationRequest(fx.Enrollment.Id, fx.AdminUser.Id, CancelledBy.System, "System actor invalid here"),
                    CancellationToken.None))
                .Should().ThrowAsync<ArgumentOutOfRangeException>();

            await FluentActions.Awaiting(() => svc.CancelAsync(
                    new EnrollmentCancellationRequest(fx.Enrollment.Id, fx.AdminUser.Id, (CancelledBy)99, "Undefined enum"),
                    CancellationToken.None))
                .Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        // Enrollment and balances remain completely untouched.
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id)).PendingBalance.Should().Be(900_000m);
        (await Db.Transactions.AsNoTracking().CountAsync(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)).Should().Be(0);
    }

    [Fact]
    public async Task InvalidStatusGuards_RejectCompletedAndAlreadyCancelledForAllThreeActors()
    {
        // Completed enrollment: Student, Tutor, and Admin all rejected with 409 Conflict and exact messages.
        var fxCompleted = await SetupActiveEnrollmentAsync();
        var sessions = await Db.Sessions
            .Include(s => s.Enrollment)
            .Where(s => s.EnrollmentId == fxCompleted.Enrollment.Id)
            .ToListAsync();
        foreach (var s in sessions)
        {
            s.Schedule(DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
            await Db.SaveChangesAsync();
            await SeedHelper.CompleteAndReleasePayoutAsync(Db, s);
        }
        Db.ChangeTracker.Clear();

        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fxCompleted.Enrollment.Id))
            .Status.Should().Be(EnrollmentStatus.Completed);

        await FluentActions.Awaiting(() => SendAsAsync(fxCompleted.StudentUser.Id, UserRole.Student,
                new CancelEnrollmentCommand(fxCompleted.Enrollment.Id, "Trying cancel completed")))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Completed*Only Active*");

        await FluentActions.Awaiting(() => SendAsAsync(fxCompleted.TutorUser.Id, UserRole.Tutor,
                new TutorCannotContinueCommand(fxCompleted.Enrollment.Id, "Trying discontinue completed")))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Completed*Only Active*");

        await FluentActions.Awaiting(() => SendAsAsync(fxCompleted.AdminUser.Id, UserRole.Admin,
                new AdminCancelEnrollmentCommand(fxCompleted.Enrollment.Id, "Admin cancel completed")))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("Cannot cancel an enrollment that is already completed.");

        // Cancelled enrollment: Student, Tutor, and Admin all rejected with 409 Conflict.
        var fxCancelled = await SetupActiveEnrollmentAsync();
        await SendAsAsync(fxCancelled.StudentUser.Id, UserRole.Student,
            new CancelEnrollmentCommand(fxCancelled.Enrollment.Id, "Initial valid cancel"));

        await FluentActions.Awaiting(() => SendAsAsync(fxCancelled.StudentUser.Id, UserRole.Student,
                new CancelEnrollmentCommand(fxCancelled.Enrollment.Id, "Repeat student cancel")))
            .Should().ThrowAsync<ConflictException>();

        await FluentActions.Awaiting(() => SendAsAsync(fxCancelled.TutorUser.Id, UserRole.Tutor,
                new TutorCannotContinueCommand(fxCancelled.Enrollment.Id, "Tutor cancel after cancelled")))
            .Should().ThrowAsync<ConflictException>();

        await FluentActions.Awaiting(() => SendAsAsync(fxCancelled.AdminUser.Id, UserRole.Admin,
                new AdminCancelEnrollmentCommand(fxCancelled.Enrollment.Id, "Admin cancel after cancelled")))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("Enrollment is already cancelled.");
    }

    [Fact]
    public async Task AdminCancel_SoftDeletedSubject_IgnoresQueryFiltersAndRetainsSubjectName()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var subject = await Db.Subjects.SingleAsync(s => s.Id == fx.Service.SubjectId);
        var originalSubjectName = subject.Name;
        subject.SoftDelete(fx.AdminUser.Id, DateTime.UtcNow);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var dto = await SendAsAsync(fx.AdminUser.Id, UserRole.Admin,
            new AdminCancelEnrollmentCommand(fx.Enrollment.Id, "Admin cancelling enrollment with soft-deleted subject"));

        dto.Status.Should().Be(EnrollmentStatus.Cancelled);
        dto.SubjectName.Should().Be(originalSubjectName);
    }

    [Fact]
    public async Task PartiallyReleasedFourSessionPackage_RefundsOnlyRemainingSnapshotAmount_EvenAfterServicePriceChanges()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, existingService) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // 4-session package at 1,200,000 VND (300,000 VND per session).
        var fourSessionService = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = existingService.SubjectId,
            Title = $"4-Session Package {Guid.NewGuid():N}",
            Description = "Snapshot refund integrity package",
            Price = 1_200_000m,
            TotalSessions = 4,
            SessionDurationMinutes = 60,
            CreatedAt = DateTime.UtcNow
        };
        fourSessionService.Publish();
        Db.Services.Add(fourSessionService);
        await Db.SaveChangesAsync();

        var bookingDto = await SendAsAsync(studentUser.Id, UserRole.Student, new CreateBookingCommand(fourSessionService.Id));
        var booking = await Db.Bookings
            .Include(b => b.StudentProfile)
            .Include(b => b.TutorProfile)
            .FirstAsync(b => b.Id == bookingDto.Id);
        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        // Complete and release payout for 2 of the 4 sessions (600,000 gross released, 600,000 remaining in escrow).
        var sessions = await Db.Sessions
            .Where(s => s.EnrollmentId == enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();
        for (var i = 0; i < 2; i++)
        {
            sessions[i].Schedule(DateTime.UtcNow.AddHours(-4 + i), DateTime.UtcNow.AddHours(-3 + i));
            await Db.SaveChangesAsync();
            await SeedHelper.CompleteAndReleasePayoutAsync(Db, sessions[i]);
        }

        // Mutate the live Service price after purchase (must NOT affect snapshot refund!).
        await Db.Services
            .Where(s => s.Id == fourSessionService.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 2_400_000m));
        Db.ChangeTracker.Clear();

        // Schedule remaining session #3 safely past the 2h minimum-notice boundary (2h05m ahead).
        var session3 = await Db.Sessions.SingleAsync(s => s.Id == sessions[2].Id);
        var justOutsideNotice = DateTime.UtcNow.AddHours(2).AddMinutes(5);
        session3.Schedule(justOutsideNotice, justOutsideNotice.AddHours(1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await SendAsAsync(studentUser.Id, UserRole.Student,
            new CancelEnrollmentCommand(enrollment.Id, "Cancelling remaining 2 sessions after price change"));

        result.Status.Should().Be(EnrollmentStatus.Cancelled);

        var tutorWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        var studentWallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == studentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(600_000m);

        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.StudentRefund);
        refundTx.Amount.Should().Be(600_000m);

        var finalSessions = await Db.Sessions.AsNoTracking()
            .Where(s => s.EnrollmentId == enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();
        finalSessions.Take(2).Should().OnlyContain(s => s.Status == SessionStatus.Completed);
        finalSessions.Skip(2).Should().OnlyContain(s => s.Status == SessionStatus.Cancelled);
    }

    [Fact]
    public async Task MinimumNoticeBoundary_1h59mRejectedForStudent_WhileJustBeyond2hAccepted()
    {
        var fxInside = await SetupActiveEnrollmentAsync();
        var insideStart = DateTime.UtcNow.AddHours(1).AddMinutes(59);
        var insideSession = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fxInside.Enrollment.Id && s.SessionNumber == 1);
        insideSession.Schedule(insideStart, insideStart.AddHours(1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        await FluentActions.Awaiting(() => SendAsAsync(fxInside.StudentUser.Id, UserRole.Student,
                new CancelEnrollmentCommand(fxInside.Enrollment.Id, "Cancelling at 1h59m before start")))
            .Should().ThrowAsync<BadRequestException>();

        var fxOutside = await SetupActiveEnrollmentAsync();
        var outsideStart = DateTime.UtcNow.AddHours(2).AddMinutes(1);
        var outsideSession = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fxOutside.Enrollment.Id && s.SessionNumber == 1);
        outsideSession.Schedule(outsideStart, outsideStart.AddHours(1));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await SendAsAsync(fxOutside.StudentUser.Id, UserRole.Student,
            new CancelEnrollmentCommand(fxOutside.Enrollment.Id, "Cancelling at 2h01m before start"));
        result.Status.Should().Be(EnrollmentStatus.Cancelled);
    }

    [Fact]
    public async Task RollbackIntegrity_WhenLedgerWriteFails_EnrollmentCancel_RevertsAllStateAndSendsNoOutboundNotifications()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var connString = Db.Database.GetConnectionString()!;
        var tutorWalletId = await Db.Wallets.AsNoTracking()
            .Where(w => w.UserId == fx.TutorUser.Id)
            .Select(w => w.Id)
            .SingleAsync();
        var enrollmentEntityId = fx.Enrollment.Id.ToString();

        int walletTxBefore, txBefore, auditBefore, notifBefore;
        await using (var baselineDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            walletTxBefore = await baselineDb.WalletTransactions.AsNoTracking()
                .CountAsync(wt => wt.WalletId == tutorWalletId || wt.ReferenceId == fx.Enrollment.Id);
            txBefore = await baselineDb.Transactions.AsNoTracking()
                .CountAsync(t => t.BookingId == fx.Booking.Id);
            auditBefore = await baselineDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.EntityId == enrollmentEntityId);
            notifBefore = await baselineDb.Notifications.AsNoTracking()
                .CountAsync(n => n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id);
        }

        var failingInterceptor = new FailOnLedgerInsertInterceptor();
        var emailRecorder = new RecordingEmailSender();
        var realtimeMock = new Mock<IRealtimeNotifier>(MockBehavior.Strict);

        var failingOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(failingInterceptor)
            .Options;

        await using (var failingDb = new AppDbContext(failingOpts))
        {
            var actor = new TestCurrentUserService();
            actor.Set(fx.StudentUser.Id, UserRole.Student);
            var txLock = Factory.Services.GetRequiredService<ITransactionLock>();
            var notifications = new NotificationService(
                failingDb,
                emailRecorder,
                StubIntegrationClock.Instance,
                Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "http://localhost:5173" }),
                NullLogger<NotificationService>.Instance,
                realtimeMock.Object);
            var cancellationService = new EnrollmentCancellationService(
                notifications,
                failingDb,
                StubIntegrationClock.Instance,
                new AuditLogService(failingDb, new HttpContextAccessor(), StubIntegrationClock.Instance),
                actor,
                new StudentWalletService(failingDb, txLock),
                new SessionSchedulePolicy(Microsoft.Extensions.Options.Options.Create(new SchedulingOptions()), StubIntegrationClock.Instance),
                txLock);
            var handler = new CancelEnrollmentCommandHandler(actor, cancellationService);

            var act = () => handler.Handle(
                new CancelEnrollmentCommand(fx.Enrollment.Id, "Simulated ledger failure on enrollment cancel"),
                CancellationToken.None);
            (await act.Should().ThrowAsync<DbUpdateException>())
                .WithInnerException<InvalidOperationException>()
                .WithMessage("*Simulated WalletTransactions insert failure*");
        }

        failingInterceptor.Triggered.Should().BeTrue();
        emailRecorder.Sent.Should().BeEmpty();
        realtimeMock.VerifyNoOtherCalls();

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyDb.Enrollments.AsNoTracking().SingleAsync(e => e.Id == fx.Enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);
        (await verifyDb.Sessions.AsNoTracking().CountAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.Status == SessionStatus.Cancelled)).Should().Be(0);
        (await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId)).PendingBalance.Should().Be(900_000m);
        (await verifyDb.Wallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == fx.StudentUser.Id)).Should().BeNull();
        (await verifyDb.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.WalletId == tutorWalletId || wt.ReferenceId == fx.Enrollment.Id)).Should().Be(walletTxBefore);
        (await verifyDb.Transactions.AsNoTracking()
            .CountAsync(t => t.BookingId == fx.Booking.Id)).Should().Be(txBefore);
        (await verifyDb.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntityId == enrollmentEntityId)).Should().Be(auditBefore);
        (await verifyDb.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id)).Should().Be(notifBefore);
    }

    [Fact]
    public async Task RollbackIntegrity_WhenLedgerWriteFails_SessionCancel_RevertsAllStateAndSendsNoOutboundNotifications()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);
        var connString = Db.Database.GetConnectionString()!;
        var tutorWalletId = await Db.Wallets.AsNoTracking()
            .Where(w => w.UserId == fx.TutorUser.Id)
            .Select(w => w.Id)
            .SingleAsync();
        var sessionEntityId = session1.Id.ToString();

        int walletTxBefore, txBefore, auditBefore, notifBefore;
        await using (var baselineDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        {
            walletTxBefore = await baselineDb.WalletTransactions.AsNoTracking()
                .CountAsync(wt => wt.WalletId == tutorWalletId || wt.ReferenceId == session1.Id);
            txBefore = await baselineDb.Transactions.AsNoTracking()
                .CountAsync(t => t.BookingId == fx.Booking.Id);
            auditBefore = await baselineDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.EntityId == sessionEntityId);
            notifBefore = await baselineDb.Notifications.AsNoTracking()
                .CountAsync(n => n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id);
        }

        var failingInterceptor = new FailOnLedgerInsertInterceptor();
        var emailRecorder = new RecordingEmailSender();
        var realtimeMock = new Mock<IRealtimeNotifier>(MockBehavior.Strict);

        var failingOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(failingInterceptor)
            .Options;

        await using (var failingDb = new AppDbContext(failingOpts))
        {
            var actor = new TestCurrentUserService();
            actor.Set(fx.StudentUser.Id, UserRole.Student);
            var txLock = Factory.Services.GetRequiredService<ITransactionLock>();
            var notifications = new NotificationService(
                failingDb,
                emailRecorder,
                StubIntegrationClock.Instance,
                Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "http://localhost:5173" }),
                NullLogger<NotificationService>.Instance,
                realtimeMock.Object);
            var handler = new CancelSessionCommandHandler(
                notifications,
                failingDb,
                StubIntegrationClock.Instance,
                new AuditLogService(failingDb, new HttpContextAccessor(), StubIntegrationClock.Instance),
                actor,
                new StudentWalletService(failingDb, txLock),
                new SessionSchedulePolicy(Microsoft.Extensions.Options.Options.Create(new SchedulingOptions()), StubIntegrationClock.Instance),
                txLock);

            var act = () => handler.Handle(
                new CancelSessionCommand(session1.Id, "Simulated ledger failure on session cancel"),
                CancellationToken.None);
            (await act.Should().ThrowAsync<DbUpdateException>())
                .WithInnerException<InvalidOperationException>()
                .WithMessage("*Simulated WalletTransactions insert failure*");
        }

        failingInterceptor.Triggered.Should().BeTrue();
        emailRecorder.Sent.Should().BeEmpty();
        realtimeMock.VerifyNoOtherCalls();

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        (await verifyDb.Sessions.AsNoTracking().SingleAsync(s => s.Id == session1.Id)).Status.Should().Be(SessionStatus.Unscheduled);
        (await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == tutorWalletId)).PendingBalance.Should().Be(900_000m);
        (await verifyDb.Wallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == fx.StudentUser.Id)).Should().BeNull();
        (await verifyDb.WalletTransactions.AsNoTracking()
            .CountAsync(wt => wt.WalletId == tutorWalletId || wt.ReferenceId == session1.Id)).Should().Be(walletTxBefore);
        (await verifyDb.Transactions.AsNoTracking()
            .CountAsync(t => t.BookingId == fx.Booking.Id)).Should().Be(txBefore);
        (await verifyDb.AuditLogs.AsNoTracking()
            .CountAsync(a => a.EntityId == sessionEntityId)).Should().Be(auditBefore);
        (await verifyDb.Notifications.AsNoTracking()
            .CountAsync(n => n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id)).Should().Be(notifBefore);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_CancelSession_And_CancelEnrollment_NeverDoubleRefunds()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var connString = Db.Database.GetConnectionString()!;
        var session1 = await Db.Sessions.AsNoTracking()
            .SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);

        Task<string> sessionTask;
        Task<string> enrollmentTask;

        await using (var barrierTx = await Db.Database.BeginTransactionAsync())
        {
            await Db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {session1.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            sessionTask = Task.Run(async () =>
            {
                try
                {
                    await SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                        new CancelSessionCommand(session1.Id, "Barriered single session cancel"));
                    return "OK";
                }
                catch (ConflictException)
                {
                    return "CONFLICT";
                }
            });

            enrollmentTask = Task.Run(async () =>
            {
                try
                {
                    await SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                        new CancelEnrollmentCommand(fx.Enrollment.Id, "Barriered whole enrollment cancel"));
                    return "OK";
                }
                catch (ConflictException)
                {
                    return "CONFLICT";
                }
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(
                    Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), sessionTask, enrollmentTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var outcomes = await Task.WhenAll(sessionTask, enrollmentTask).WaitAsync(TimeSpan.FromSeconds(15));
        outcomes[1].Should().Be("OK");
        outcomes[0].Should().BeOneOf("OK", "CONFLICT");

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var enrollment = await verifyDb.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .SingleAsync(e => e.Id == fx.Enrollment.Id);
        enrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
        enrollment.Sessions.Should().OnlyContain(s => s.Status == SessionStatus.Cancelled);

        var tutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        tutorWallet.PendingBalance.Should().Be(0m);
        studentWallet.AvailableBalance.Should().Be(900_000m);

        var refundTxs = await verifyDb.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();
        refundTxs.Sum(t => t.Amount).Should().Be(900_000m);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_CancelEnrollment_And_AutoPayout_SerializesCleanlyWithoutDoubleSettlement()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var connString = Db.Database.GetConnectionString()!;
        var pastTime = DateTime.UtcNow.AddDays(-30);

        var session1 = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);
        session1.Schedule(pastTime.AddHours(-2), pastTime.AddHours(-1));
        session1.TryStartGracePeriod(pastTime, TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        Task<string> cancelTask;
        Task<int> payoutTask;

        await using (var barrierTx = await Db.Database.BeginTransactionAsync())
        {
            await Db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {session1.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            cancelTask = Task.Run(async () =>
            {
                try
                {
                    await SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                        new CancelEnrollmentCommand(fx.Enrollment.Id, "Barriered cancel racing auto-payout"));
                    return "CANCELLED";
                }
                catch (ConflictException)
                {
                    return "CONFLICT";
                }
            });

            payoutTask = Task.Run(async () =>
            {
                using var payoutScope = Factory.Services.CreateScope();
                var payoutService = payoutScope.ServiceProvider.GetRequiredService<ISessionPayoutService>();
                return await payoutService.ProcessDueSessionsAsync(CancellationToken.None);
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(
                    Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, payoutTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var cancelOutcome = await cancelTask.WaitAsync(TimeSpan.FromSeconds(15));
        await payoutTask.WaitAsync(TimeSpan.FromSeconds(15));
        cancelOutcome.Should().BeOneOf("CANCELLED", "CONFLICT");

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var finalEnrollment = await verifyDb.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .SingleAsync(e => e.Id == fx.Enrollment.Id);
        var finalSession1 = finalEnrollment.Sessions.Single(s => s.Id == session1.Id);
        finalSession1.Status.Should().Be(SessionStatus.Completed);
        finalSession1.IsPayoutReleased.Should().BeTrue();

        var tutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await verifyDb.Wallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == fx.StudentUser.Id);
        var payoutTxs = await verifyDb.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.SessionPayoutCredit)
            .ToListAsync();
        var refundTxs = await verifyDb.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();

        payoutTxs.Should().ContainSingle();
        payoutTxs[0].Amount.Should().Be(300_000m);
        payoutTxs[0].PayoutAmount.Should().Be(270_000m);
        payoutTxs[0].PlatformFeeAmount.Should().Be(30_000m);
        tutorWallet.AvailableBalance.Should().Be(1_270_000m);

        if (cancelOutcome == "CANCELLED")
        {
            finalEnrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
            finalEnrollment.Sessions.Where(s => s.Id != session1.Id).Should().OnlyContain(s => s.Status == SessionStatus.Cancelled);
            tutorWallet.PendingBalance.Should().Be(0m);
            studentWallet!.AvailableBalance.Should().Be(600_000m);
            refundTxs.Should().ContainSingle().Which.Amount.Should().Be(600_000m);
        }
        else
        {
            finalEnrollment.Status.Should().Be(EnrollmentStatus.Active);
            finalEnrollment.Sessions.Where(s => s.Id != session1.Id).Should().OnlyContain(s => s.Status == SessionStatus.Unscheduled);
            tutorWallet.PendingBalance.Should().Be(600_000m);
            (studentWallet?.AvailableBalance ?? 0m).Should().Be(0m);
            refundTxs.Should().BeEmpty();
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_CancelEnrollment_And_AdminResolveDispute_SerializesCleanlyWithoutDoubleRefund()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var connString = Db.Database.GetConnectionString()!;
        var now = DateTime.UtcNow;

        var session1 = await Db.Sessions.SingleAsync(s => s.EnrollmentId == fx.Enrollment.Id && s.SessionNumber == 1);
        session1.Schedule(now.AddHours(-3), now.AddHours(-2));
        session1.TryStartGracePeriod(now, TimeSpan.FromHours(12));
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var dispute = await SendAsAsync(fx.StudentUser.Id, UserRole.Student, new CreateDisputeCommand(
            SessionId: session1.Id,
            Reason: DisputeReason.QualityIssue,
            Description: "Dispute racing concurrent enrollment cancellation."));

        await SendAsAsync(fx.StudentUser.Id, UserRole.Student, new UploadDisputeEvidenceCommand(
            DisputeId: dispute.Id,
            FileName: "proof.png",
            Content: new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }),
            FileSizeBytes: 12));

        Task<string> cancelTask;
        Task resolveTask;

        await using (var barrierTx = await Db.Database.BeginTransactionAsync())
        {
            await Db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {session1.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(Db);

            cancelTask = Task.Run(async () =>
            {
                try
                {
                    await SendAsAsync(fx.StudentUser.Id, UserRole.Student,
                        new CancelEnrollmentCommand(fx.Enrollment.Id, "Barriered cancel racing dispute resolution"));
                    return "CANCELLED";
                }
                catch (ConflictException)
                {
                    return "CONFLICT";
                }
            });

            resolveTask = Task.Run(async () =>
            {
                await SendAsAsync(fx.AdminUser.Id, UserRole.Admin, new AdminResolveDisputeCommand(
                    DisputeId: dispute.Id,
                    Decision: DisputeResolutionDecision.StudentWinsFullRefund,
                    CustomRefundAmount: null,
                    AdminNotes: "Full refund for disputed session 1."));
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(
                    Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), cancelTask, resolveTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var cancelOutcome = await cancelTask.WaitAsync(TimeSpan.FromSeconds(15));
        await resolveTask.WaitAsync(TimeSpan.FromSeconds(15));
        cancelOutcome.Should().BeOneOf("CANCELLED", "CONFLICT");

        await using var verifyDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var finalDispute = await verifyDb.Disputes.AsNoTracking().SingleAsync(d => d.Id == dispute.Id);
        finalDispute.Status.Should().Be(DisputeStatus.Resolved);

        var finalEnrollment = await verifyDb.Enrollments.AsNoTracking()
            .Include(e => e.Sessions)
            .SingleAsync(e => e.Id == fx.Enrollment.Id);
        finalEnrollment.Sessions.Single(s => s.Id == session1.Id).Status.Should().Be(SessionStatus.Completed);

        var tutorWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.TutorUser.Id);
        var studentWallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == fx.StudentUser.Id);
        var refundTxs = await verifyDb.Transactions.AsNoTracking()
            .Where(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund)
            .ToListAsync();

        // Exact conservation in either legal serialization order.
        (tutorWallet.PendingBalance + studentWallet.AvailableBalance).Should().Be(900_000m);

        if (cancelOutcome == "CANCELLED")
        {
            finalEnrollment.Status.Should().Be(EnrollmentStatus.Cancelled);
            finalEnrollment.Sessions.Where(s => s.Id != session1.Id).Should().OnlyContain(s => s.Status == SessionStatus.Cancelled);
            tutorWallet.PendingBalance.Should().Be(0m);
            studentWallet.AvailableBalance.Should().Be(900_000m);
            refundTxs.Should().HaveCount(2);
            refundTxs.Sum(t => t.Amount).Should().Be(900_000m);
        }
        else
        {
            finalEnrollment.Status.Should().Be(EnrollmentStatus.Active);
            finalEnrollment.Sessions.Where(s => s.Id != session1.Id).Should().OnlyContain(s => s.Status == SessionStatus.Unscheduled);
            tutorWallet.PendingBalance.Should().Be(600_000m);
            studentWallet.AvailableBalance.Should().Be(300_000m);
            refundTxs.Should().ContainSingle().Which.Amount.Should().Be(300_000m);
        }
    }

    private sealed class FailOnLedgerInsertInterceptor : DbCommandInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"WalletTransactions\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new InvalidOperationException("Simulated WalletTransactions insert failure.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"WalletTransactions\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new InvalidOperationException("Simulated WalletTransactions insert failure.");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
