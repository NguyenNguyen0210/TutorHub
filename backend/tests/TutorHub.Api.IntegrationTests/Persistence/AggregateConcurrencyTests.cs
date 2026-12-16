using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Reviews.AdminModerateReview;
using TutorHub.Application.Features.Reviews.CreateEnrollmentReview;
using TutorHub.Application.Features.Tutors.GetMyProfile;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.Users.BanUser;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class AggregateConcurrencyTests : IntegrationTestBase
{
    public AggregateConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task TwoDisputeResolutions_OnDifferentSessions_PreserveProgressAndMoney()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        service.TotalSessions = 2; service.Price = 200_000; await Db.SaveChangesAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var purchase = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.Include(b => b.StudentProfile).Include(b => b.TutorProfile).SingleAsync(b => b.Id == purchase.Id);
        var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
        booking.MarkPaid(DateTime.UtcNow);
        var now = DateTime.UtcNow; var disputes = new List<Dispute>();
        foreach (var session in enrollment.Sessions)
        {
            session.Schedule(now.AddHours(-3), now.AddHours(-2));
            session.TryStartGracePeriod(now.AddHours(-2), TimeSpan.FromHours(12));
            session.ReportIssue(studentUser.Id, "Other", "Concurrent dispute review", now);
            var dispute = new Dispute { Id = Guid.NewGuid(), SessionId = session.Id, InitiatorUserId = studentUser.Id,
                RespondentUserId = tutor.UserId, Reason = DisputeReason.Other, Description = "Concurrent dispute review" };
            dispute.SetFinancialHold(session.SessionPrice, FinancialHoldType.EscrowHold, FinancialHoldStatus.Active, now);
            dispute.Evidences.Add(new DisputeEvidence { Id = Guid.NewGuid(), DisputeId = dispute.Id, UploadedByUserId = studentUser.Id,
                FileName = "test.pdf", FileUrl = "managed-test", ContentType = "application/pdf", FileSizeBytes = 100 });
            Db.Disputes.Add(dispute); disputes.Add(dispute);
        }
        await Db.SaveChangesAsync(); Db.ChangeTracker.Clear();
        SetCurrentUser(admin.Id, UserRole.Admin);
        await Task.WhenAll(disputes.Select(d => SendAsync(new AdminResolveDisputeCommand(d.Id,
            DisputeResolutionDecision.TutorWinsReleaseEarning, null, "Reviewed the session evidence."))));
        var final = await Db.Enrollments.AsNoTracking().Include(e => e.Sessions).SingleAsync(e => e.Id == enrollment.Id);
        Assert.Equal(EnrollmentStatus.Completed, final.Status);
        Assert.Equal(2, final.CompletedSessions);
        Assert.All(final.Sessions, s => Assert.True(s.IsPayoutReleased));
        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.TutorProfileId == tutor.Id);
        Assert.Equal(0m, wallet.PendingBalance); Assert.Equal(1_180_000m, wallet.AvailableBalance);
        Assert.Equal(2, await Db.Transactions.CountAsync(t => t.BookingId == booking.Id && t.Type == TransactionType.SessionPayoutCredit));
    }

    [Fact]
    public async Task ConcurrentReviews_OnDifferentContracts_RecomputeSameTutorAggregate()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        service.TotalSessions = 1; await Db.SaveChangesAsync();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var ids = new List<Guid>();
        for (int index = 0; index < 2; index++)
        {
            var purchase = await SendAsync(new CreateBookingCommand(service.Id));
            var booking = await Db.Bookings.Include(b => b.StudentProfile).Include(b => b.TutorProfile).SingleAsync(b => b.Id == purchase.Id);
            var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
            booking.MarkPaid(DateTime.UtcNow);
            var session = enrollment.Sessions.Single();
            session.Schedule(DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-2).AddHours(1));
            session.Complete(); enrollment.RecordCompletedSession(session.Id);
            await Db.SaveChangesAsync(); ids.Add(enrollment.Id);
        }
        Db.ChangeTracker.Clear();
        await Task.WhenAll(SendAsync(new CreateEnrollmentReviewCommand(ids[0], 2, "Clear explanations, room for improvement.")),
            SendAsync(new CreateEnrollmentReviewCommand(ids[1], 4, "Good learning experience overall.")));

        var publicProfile = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        Assert.Equal(2, publicProfile.TotalReviews);
        Assert.Equal(3m, publicProfile.RatingAvg);

        SetCurrentUser(tutor.UserId, UserRole.Tutor);
        var myProfile = await SendAsync(new GetMyProfileQuery());
        Assert.Equal(2, myProfile.TotalReviews);
        Assert.Equal(3m, myProfile.RatingAvg);
    }

    [Fact]
    public async Task TwoAdminsModeratingSameReview_OnlyOneSucceedsAndWritesSingleAudit()
    {
        var (_, tutor, admin1) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin1.Id);
        service.TotalSessions = 1;
        var admin2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"admin2_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Second Admin",
            Role = UserRole.Admin,
            Status = AccountStatus.Active
        };
        Db.Users.Add(admin2);
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var purchase = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.Include(b => b.StudentProfile).Include(b => b.TutorProfile).SingleAsync(b => b.Id == purchase.Id);
        var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
        booking.MarkPaid(DateTime.UtcNow);
        var session = enrollment.Sessions.Single();
        session.Schedule(DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-2).AddHours(1));
        session.Complete();
        enrollment.RecordCompletedSession(session.Id);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var review = await SendAsync(new CreateEnrollmentReviewCommand(enrollment.Id, 1, "Abusive content to moderate."));

        SetCurrentUser(admin1.Id, UserRole.Admin);

        async Task<bool> TryModerateAsync(Guid adminUserId, string reason)
        {
            try
            {
                await SendAsAsync(adminUserId, UserRole.Admin, new AdminModerateReviewCommand(review.Id, reason));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(
            TryModerateAsync(admin1.Id, "Admin 1 removal reason"),
            TryModerateAsync(admin2.Id, "Admin 2 removal reason"));

        Assert.Equal(1, results.Count(succeeded => succeeded));
        Assert.Equal(1, results.Count(succeeded => !succeeded));

        var audits = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "REVIEW_MODERATED" && a.EntityId == review.Id.ToString())
            .ToListAsync();
        Assert.Single(audits);
        var audit = audits[0];
        Assert.Contains(audit.UserId, new Guid?[] { admin1.Id, admin2.Id });
        var expectedReason = audit.UserId == admin1.Id ? "Admin 1 removal reason" : "Admin 2 removal reason";
        Assert.Contains(expectedReason, audit.NewValuesJson ?? string.Empty);

        var finalProfile = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        Assert.Equal(0, finalProfile.TotalReviews);
        Assert.Equal(0m, finalProfile.RatingAvg);
    }

    [Fact]
    public async Task TwoAdminsBanningEachOther_ProtectsLastActiveAdmin()
    {
        var priorActiveAdminIds = await Db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync();

        if (priorActiveAdminIds.Count > 0)
        {
            await Db.Users
                .Where(u => priorActiveAdminIds.Contains(u.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Suspended));
        }

        try
        {
            var adminA = new User
            {
                Id = Guid.NewGuid(),
                Email = $"adminA_{Guid.NewGuid():N}@test.com",
                PasswordHash = "hash",
                FullName = "Admin A",
                Role = UserRole.Admin,
                Status = AccountStatus.Active
            };
            var adminB = new User
            {
                Id = Guid.NewGuid(),
                Email = $"adminB_{Guid.NewGuid():N}@test.com",
                PasswordHash = "hash",
                FullName = "Admin B",
                Role = UserRole.Admin,
                Status = AccountStatus.Active
            };
            Db.Users.AddRange(adminA, adminB);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            async Task<bool> TryBanAsync(Guid actorId, Guid targetId, string reason)
            {
                try
                {
                    await SendAsAsync(actorId, UserRole.Admin, new BanUserCommand(targetId, reason));
                    return true;
                }
                catch (ConflictException)
                {
                    return false;
                }
            }

            var results = await Task.WhenAll(
                TryBanAsync(adminA.Id, adminB.Id, "Admin A bans B"),
                TryBanAsync(adminB.Id, adminA.Id, "Admin B bans A"));

            Assert.Equal(1, results.Count(succeeded => succeeded));
            Assert.Equal(1, results.Count(succeeded => !succeeded));

            var pair = await Db.Users.AsNoTracking()
                .Where(u => u.Id == adminA.Id || u.Id == adminB.Id)
                .ToListAsync();
            var survivor = Assert.Single(pair, u => u.Status == AccountStatus.Active);
            var banned = Assert.Single(pair, u => u.Status == AccountStatus.Banned);

            var targetIds = new[] { adminA.Id.ToString(), adminB.Id.ToString() };
            var banAudits = await Db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == "USER_BANNED" && targetIds.Contains(a.EntityId))
                .ToListAsync();
            var banAudit = Assert.Single(banAudits);
            Assert.Equal(survivor.Id, banAudit.UserId);
            Assert.Equal(banned.Id.ToString(), banAudit.EntityId);
        }
        finally
        {
            if (priorActiveAdminIds.Count > 0)
            {
                await Db.Users
                    .Where(u => priorActiveAdminIds.Contains(u.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Active));
            }
        }
    }

    [Fact]
    public async Task ConcurrentHttpRequests_WithDistinctJwts_ResolveDistinctActorsAndAuditLogs()
    {
        var admin1 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"httpadmin1_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "HTTP Admin 1",
            Role = UserRole.Admin,
            Status = AccountStatus.Active
        };
        var admin2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"httpadmin2_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "HTTP Admin 2",
            Role = UserRole.Admin,
            Status = AccountStatus.Active
        };
        var student1 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"httpstudent1_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "HTTP Student 1",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var student2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"httpstudent2_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "HTTP Student 2",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.AddRange(admin1, admin2, student1, student2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        using var client1 = Factory.CreateClient();
        using var client2 = Factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin1));
        client2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin2));

        var responses = await Task.WhenAll(
            client1.PostAsJsonAsync($"/api/v1/admin/users/{student1.Id}/ban", new { reason = "Violation by student 1" }),
            client2.PostAsJsonAsync($"/api/v1/admin/users/{student2.Id}/ban", new { reason = "Violation by student 2" }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var audit1 = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "USER_BANNED" && a.EntityId == student1.Id.ToString());
        var audit2 = await Db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "USER_BANNED" && a.EntityId == student2.Id.ToString());

        Assert.Equal(admin1.Id, audit1.UserId);
        Assert.Equal(admin2.Id, audit2.UserId);
    }
}
