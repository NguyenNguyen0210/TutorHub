using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Sessions.CancelSession;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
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
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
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
    public async Task TutorCannotContinue_BatchCancelsPendingReminders_AndProcessingWorkerSkipsGhostReminder()
    {
        var fx = await SetupActiveEnrollmentAsync();
        var sessions = await Db.Sessions
            .Where(s => s.EnrollmentId == fx.Enrollment.Id)
            .OrderBy(s => s.SessionNumber)
            .ToListAsync();

        var now = DateTime.UtcNow;
        var reminderEvents = new List<SessionReminderDueEvent>();
        for (var i = 0; i < sessions.Count; i++)
        {
            var start = now.AddDays(2 + i);
            sessions[i].Schedule(start, start.AddHours(1), now);

            var evt = new SessionReminderDueEvent(
                sessions[i].Id, fx.Enrollment.Id, fx.StudentUser.Id, fx.TutorUser.Id, start);
            reminderEvents.Add(evt);

            Db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                EventId = evt.EventId,
                EventType = BusinessEventTypes.SessionReminderDue,
                AggregateType = "Session",
                AggregateId = sessions[i].Id,
                Payload = JsonSerializer.Serialize(evt),
                Status = OutboxMessageStatus.Pending,
                OccurredAt = now,
                NextAttemptAt = start.AddHours(-24),
                CreatedAt = now
            });
        }

        // Simulate a worker that already claimed a reminder into Processing right before cancel
        var claimedReminderEvent = new SessionReminderDueEvent(
            sessions[0].Id, fx.Enrollment.Id, fx.StudentUser.Id, fx.TutorUser.Id, sessions[0].StartAt!.Value);
        Db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventId = claimedReminderEvent.EventId,
            EventType = BusinessEventTypes.SessionReminderDue,
            AggregateType = "Session",
            AggregateId = sessions[0].Id,
            Payload = JsonSerializer.Serialize(claimedReminderEvent),
            Status = OutboxMessageStatus.Processing,
            OccurredAt = now,
            NextAttemptAt = now,
            CreatedAt = now
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(fx.TutorUser.Id, UserRole.Tutor);
        await SendAsync(new TutorCannotContinueCommand(fx.Enrollment.Id, "Tutor relocating abroad"));

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var pendingRemaining = await Db.OutboxMessages.AsNoTracking()
            .CountAsync(m => sessionIds.Contains(m.AggregateId)
                && m.EventType == BusinessEventTypes.SessionReminderDue
                && m.Status == OutboxMessageStatus.Pending);
        pendingRemaining.Should().Be(0);

        var cancelledCount = await Db.OutboxMessages.AsNoTracking()
            .CountAsync(m => sessionIds.Contains(m.AggregateId)
                && m.EventType == BusinessEventTypes.SessionReminderDue
                && m.Status == OutboxMessageStatus.Cancelled);
        cancelledCount.Should().Be(3);

        // Now dispatch the already-claimed Processing reminder event through MediatR IPublisher
        using var dispatchScope = Factory.Services.CreateScope();
        var publisher = dispatchScope.ServiceProvider.GetRequiredService<IPublisher>();
        await publisher.Publish(claimedReminderEvent, CancellationToken.None);

        var ghostNotifications = await Db.Notifications.AsNoTracking()
            .CountAsync(n => (n.UserId == fx.StudentUser.Id || n.UserId == fx.TutorUser.Id)
                && n.Type == BusinessEventTypes.SessionReminderDue);
        ghostNotifications.Should().Be(0);
    }

    [Fact]
    public async Task RollbackIntegrity_WhenEscrowInsufficient_LeavesBalancesLedgerAuditAndOutboxUnchanged()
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
        var outboxBefore = await Db.OutboxMessages.AsNoTracking().CountAsync();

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
        (await Db.OutboxMessages.AsNoTracking().CountAsync()).Should().Be(outboxBefore);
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
    public async Task InstantWalletRefund_EmitsBothOutboxEvents_AndDeliversSingleCompletedNotificationAndEmail()
    {
        var fx = await SetupActiveEnrollmentAsync();

        SetCurrentUser(fx.StudentUser.Id, UserRole.Student);
        await SendAsync(new CancelEnrollmentCommand(fx.Enrollment.Id, "Testing single notification for instant refund"));

        var refundTx = await Db.Transactions.AsNoTracking()
            .SingleAsync(t => t.BookingId == fx.Booking.Id && t.Type == TransactionType.StudentRefund);

        var outboxEvents = await Db.OutboxMessages.AsNoTracking()
            .Where(m => m.AggregateId == refundTx.Id)
            .ToListAsync();
        outboxEvents.Select(m => m.EventType).Should().BeEquivalentTo(new[]
        {
            BusinessEventTypes.RefundCreated,
            BusinessEventTypes.RefundCompleted
        });

        // Dispatch both Outbox events through MediatR IPublisher (same path as OutboxDispatcherJob)
        using var dispatchScope = Factory.Services.CreateScope();
        var publisher = dispatchScope.ServiceProvider.GetRequiredService<IPublisher>();

        var createdPayload = JsonSerializer.Deserialize<RefundCreatedEvent>(
            outboxEvents.Single(m => m.EventType == BusinessEventTypes.RefundCreated).Payload,
            JsonOptions)!;
        var completedPayload = JsonSerializer.Deserialize<RefundCompletedEvent>(
            outboxEvents.Single(m => m.EventType == BusinessEventTypes.RefundCompleted).Payload,
            JsonOptions)!;

        await publisher.Publish(createdPayload, CancellationToken.None);
        await publisher.Publish(completedPayload, CancellationToken.None);

        var studentNotifications = await Db.Notifications.AsNoTracking()
            .Where(n => n.UserId == fx.StudentUser.Id &&
                (n.Type == BusinessEventTypes.RefundCreated || n.Type == BusinessEventTypes.RefundCompleted))
            .ToListAsync();
        studentNotifications.Should().ContainSingle()
            .Which.Type.Should().Be(BusinessEventTypes.RefundCompleted);

        var studentEmails = await Db.EmailDeliveries.AsNoTracking()
            .Where(e => e.ToEmail == fx.StudentUser.Email)
            .ToListAsync();
        studentEmails.Should().ContainSingle();
    }
}
