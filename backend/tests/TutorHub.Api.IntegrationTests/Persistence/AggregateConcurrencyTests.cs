using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Reports.ResolveReport;
using TutorHub.Application.Features.Reviews.AdminModerateReview;
using TutorHub.Application.Features.Reviews.CreateEnrollmentReview;
using TutorHub.Application.Features.Tutors.GetMyProfile;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.Users.BanUser;
using TutorHub.Application.Features.Users.ReactivateUser;
using TutorHub.Application.Features.Users.SuspendUser;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Persistence;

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
        var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow);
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
            var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow);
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
        var enrollment = await Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>().ActivateAsync(booking, DateTime.UtcNow);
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

    [Fact]
    public async Task Barriered_TwoLastAdmins_CrossBanSuspendAndResolveReport_AlwaysKeepOneActiveAdminWithoutDeadlock()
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
            var connString = Db.Database.GetConnectionString()!;

            // Part 1: Barriered BanUser vs SuspendUser between the last two active admins.
            var adminA = new User
            {
                Id = Guid.NewGuid(),
                Email = $"last_a_{Guid.NewGuid():N}@test.com",
                PasswordHash = "hash",
                FullName = "Last Admin A",
                Role = UserRole.Admin,
                Status = AccountStatus.Active
            };
            var adminB = new User
            {
                Id = Guid.NewGuid(),
                Email = $"last_b_{Guid.NewGuid():N}@test.com",
                PasswordHash = "hash",
                FullName = "Last Admin B",
                Role = UserRole.Admin,
                Status = AccountStatus.Active
            };
            Db.Users.AddRange(adminA, adminB);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var firstAdminId = adminA.Id.CompareTo(adminB.Id) < 0 ? adminA.Id : adminB.Id;
            await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
            await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
            {
                await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {firstAdminId} FOR UPDATE");
                var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

                var banTask = Task.Run(async () =>
                {
                    try { await SendAsAsync(adminA.Id, UserRole.Admin, new BanUserCommand(adminB.Id, "Cross ban")); return true; }
                    catch (ConflictException) { return false; }
                });
                var suspendTask = Task.Run(async () =>
                {
                    try { await SendAsAsync(adminB.Id, UserRole.Admin, new SuspendUserCommand(adminA.Id, "Cross suspend")); return true; }
                    catch (ConflictException) { return false; }
                });

                try
                {
                    await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), banTask, suspendTask);
                }
                finally
                {
                    await barrierTx.CommitAsync();
                }

                var outcomes = await Task.WhenAll(banTask, suspendTask).WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(1, outcomes.Count(ok => ok));
                Assert.Equal(1, outcomes.Count(ok => !ok));
            }

            await using (var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
            {
                var remainingActive = await verifyCtx.Users.AsNoTracking()
                    .Where(u => (u.Id == adminA.Id || u.Id == adminB.Id) && u.Status == AccountStatus.Active)
                    .ToListAsync();
                Assert.Single(remainingActive);
            }

            // Part 2: Re-activate both so there are 2 active admins again, then race ResolveReport(SuspendUser) vs ResolveReport(BanUser).
            await Db.Users
                .Where(u => u.Id == adminA.Id || u.Id == adminB.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, AccountStatus.Active));

            var reporter = new User
            {
                Id = Guid.NewGuid(),
                Email = $"rep_{Guid.NewGuid():N}@test.com",
                PasswordHash = "hash",
                FullName = "Reporter User",
                Role = UserRole.Student,
                Status = AccountStatus.Active
            };
            Db.Users.Add(reporter);
            var reportAgainstB = new Report
            {
                Id = Guid.NewGuid(),
                ReportType = TrustReportType.UserConduct,
                ReporterUserId = reporter.Id,
                ReportedUserId = adminB.Id,
                Status = ReportStatus.Open,
                Description = "Report against Admin B",
                CreatedAt = DateTime.UtcNow
            };
            var reportAgainstA = new Report
            {
                Id = Guid.NewGuid(),
                ReportType = TrustReportType.UserConduct,
                ReporterUserId = reporter.Id,
                ReportedUserId = adminA.Id,
                Status = ReportStatus.Open,
                Description = "Report against Admin A",
                CreatedAt = DateTime.UtcNow
            };
            Db.Reports.AddRange(reportAgainstB, reportAgainstA);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
            await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
            {
                await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {firstAdminId} FOR UPDATE");
                var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

                var resolveB = Task.Run(async () =>
                {
                    try { await SendAsAsync(adminA.Id, UserRole.Admin, new ResolveReportCommand(reportAgainstB.Id, ReportDecision.BanUser, "Ban via report")); return true; }
                    catch (ConflictException) { return false; }
                });
                var resolveA = Task.Run(async () =>
                {
                    try { await SendAsAsync(adminB.Id, UserRole.Admin, new ResolveReportCommand(reportAgainstA.Id, ReportDecision.SuspendUser, "Suspend via report")); return true; }
                    catch (ConflictException) { return false; }
                });

                try
                {
                    await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), resolveB, resolveA);
                }
                finally
                {
                    await barrierTx.CommitAsync();
                }

                var outcomes = await Task.WhenAll(resolveB, resolveA).WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(1, outcomes.Count(ok => ok));
                Assert.Equal(1, outcomes.Count(ok => !ok));
            }

            await using (var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
            {
                var pair = await verifyCtx.Users.AsNoTracking()
                    .Where(u => u.Id == adminA.Id || u.Id == adminB.Id)
                    .ToListAsync();
                Assert.Single(pair, u => u.Status == AccountStatus.Active);
                Assert.Single(pair, u => u.Status != AccountStatus.Active);

                var reports = await verifyCtx.Reports.AsNoTracking()
                    .Where(r => r.Id == reportAgainstA.Id || r.Id == reportAgainstB.Id)
                    .ToListAsync();
                Assert.Single(reports, r => r.Status == ReportStatus.Resolved);
                Assert.Single(reports, r => r.Status == ReportStatus.Open);
            }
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
    public async Task Barriered_BanUserVsReactivateUser_OnSuspendedUser_NeverOverwritesBanBackToActive()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var target = new User
        {
            Id = Guid.NewGuid(),
            Email = $"ban_reactivate_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Suspended Target",
            Role = UserRole.Student,
            Status = AccountStatus.Suspended
        };
        Db.Users.Add(target);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        Task<bool> banTask;
        Task<bool> reactivateTask;
        await using (var barrierCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var barrierTx = await barrierCtx.Database.BeginTransactionAsync())
        {
            await barrierCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {target.Id} FOR UPDATE");
            var barrierPid = await PostgresLockWaitHelper.GetBackendPidAsync(barrierCtx);

            banTask = Task.Run(async () =>
            {
                await SendAsAsync(admin.Id, UserRole.Admin, new BanUserCommand(target.Id, "Escalated to permanent ban"));
                return true;
            });

            reactivateTask = Task.Run(async () =>
            {
                try
                {
                    await SendAsAsync(admin.Id, UserRole.Admin, new ReactivateUserCommand(target.Id));
                    return true;
                }
                catch (ConflictException)
                {
                    return false;
                }
            });

            try
            {
                await PostgresLockWaitHelper.WaitForBlockedByAsync(Db, barrierPid, minimumWaiters: 2, timeout: TimeSpan.FromSeconds(10), banTask, reactivateTask);
            }
            finally
            {
                await barrierTx.CommitAsync();
            }
        }

        var banSucceeded = await banTask.WaitAsync(TimeSpan.FromSeconds(15));
        var reactivateSucceeded = await reactivateTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(banSucceeded);

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var finalUser = await verifyCtx.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);
        // Whether Ban ran first (Reactivate rejected with Conflict) or Reactivate ran first (Suspended->Active then Active->Banned),
        // Reactivate must NEVER overwrite Banned back to Active from a stale read.
        Assert.Equal(AccountStatus.Banned, finalUser.Status);

        var banAudits = await verifyCtx.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "USER_BANNED" && a.EntityId == target.Id.ToString())
            .ToListAsync();
        Assert.Single(banAudits);
        var reactivateAudits = await verifyCtx.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "USER_REACTIVATED" && a.EntityId == target.Id.ToString())
            .ToListAsync();
        Assert.Equal(reactivateSucceeded ? 1 : 0, reactivateAudits.Count);
    }

    [Fact]
    public async Task RegularUserModeration_DoesNotWaitForLockedAdminRows()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var student1 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"nonblock1_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Student One",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var student2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"nonblock2_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Student Two",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.AddRange(student1, student2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        await using var adminLockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var adminLockTx = await adminLockCtx.Database.BeginTransactionAsync();
        // Hold the exact Admin-set lock (FOR NO KEY UPDATE) that an in-flight Admin ban/suspend acquires,
        // proving regular Student/Tutor moderation (including AuditLogs FK checks) never waits on it.
        await adminLockCtx.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM \"Users\" WHERE \"Role\" = 'Admin' AND \"Status\" = 'Active' ORDER BY \"Id\" FOR NO KEY UPDATE");

        var results = await Task.WhenAll(
            SendAsAsync(admin.Id, UserRole.Admin, new BanUserCommand(student1.Id, "Spam account 1")),
            SendAsAsync(admin.Id, UserRole.Admin, new SuspendUserCommand(student2.Id, "Abuse account 2")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AccountStatus.Banned, results[0].Status);
        Assert.Equal(AccountStatus.Suspended, results[1].Status);

        await adminLockTx.CommitAsync();
    }

    [Fact]
    public async Task RegularUserBan_UsesMinimalUserQueries_WithoutRedundantSnapshotOrReload()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var student = new User
        {
            Id = Guid.NewGuid(),
            Email = $"sqlcount_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Regular Student For SQL Count",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.Add(student);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var recorder = new SqlCommandRecorder();
        await using var ctx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(recorder)
                .Options);
        var clock = Scope.ServiceProvider.GetRequiredService<IClock>();
        var txLock = Scope.ServiceProvider.GetRequiredService<ITransactionLock>();
        var currentUser = new TestCurrentUserService();
        currentUser.Set(admin.Id, UserRole.Admin);

        var handler = new BanUserCommandHandler(
            ctx,
            clock,
            new AuditLogService(ctx, new HttpContextAccessor(), clock),
            currentUser,
            txLock);

        var result = await handler.Handle(new BanUserCommand(student.Id, "Policy violation"), CancellationToken.None);
        Assert.Equal(AccountStatus.Banned, result.Status);

        var allCommands = recorder.Commands.ToList();
        var userSelectQueries = allCommands.Count(sql =>
            sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("\"Users\"", StringComparison.Ordinal));

        // Expected regular-user BanUser SQL against "Users" (dropped from 5 -> 3):
        // 1) non-locking role peek, 2) target FOR NO KEY UPDATE lock, 3) post-lock tracked entity load.
        // Total SQL commands for BanUser on a regular user drop from 7 -> 5 (3 Users SELECT + 1 RefreshTokens SELECT + 1 SaveChanges batch).
        Assert.True(
            userSelectQueries <= 3,
            $"Expected at most 3 SELECT statements against \"Users\" for regular-user BanUser, but recorded {userSelectQueries} (total SQL={allCommands.Count}).");
        Assert.True(
            allCommands.Count <= 5,
            $"Expected at most 5 total SQL commands for regular-user BanUser, but recorded {allCommands.Count} (Users SELECT={userSelectQueries}).");
    }

    [Fact]
    public async Task ResolveReport_WithPreloadedReportedUser_RefreshesPostLockStatusAndRoleChanges()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var reporter = new User
        {
            Id = Guid.NewGuid(),
            Email = $"rep_preload_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Reporter",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var targetBanned = new User
        {
            Id = Guid.NewGuid(),
            Email = $"target_banned_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Target Banned Concurrently",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var targetPromoted = new User
        {
            Id = Guid.NewGuid(),
            Email = $"target_promoted_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Target Promoted Concurrently",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var report1 = new Report
        {
            Id = Guid.NewGuid(),
            ReportType = TrustReportType.UserConduct,
            ReporterUserId = reporter.Id,
            ReportedUserId = targetBanned.Id,
            Status = ReportStatus.Open,
            Description = "Concurrent ban test report",
            CreatedAt = DateTime.UtcNow
        };
        var report2 = new Report
        {
            Id = Guid.NewGuid(),
            ReportType = TrustReportType.UserConduct,
            ReporterUserId = reporter.Id,
            ReportedUserId = targetPromoted.Id,
            Status = ReportStatus.Open,
            Description = "Concurrent role-change test report",
            CreatedAt = DateTime.UtcNow
        };
        Db.Users.AddRange(reporter, targetBanned, targetPromoted);
        Db.Reports.AddRange(report1, report2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;

        async Task RunResolveReportWithPidAsync(Guid reportId, BackendPidCaptureInterceptor pidCapture)
        {
            await using var ctx = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseNpgsql(connString)
                    .AddInterceptors(pidCapture)
                    .Options);
            using var scope = Factory.Services.CreateScope();
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            var txLock = scope.ServiceProvider.GetRequiredService<ITransactionLock>();
            var currentUser = new TestCurrentUserService();
            currentUser.Set(admin.Id, UserRole.Admin);

            var handler = new ResolveReportCommandHandler(
                new RecordingEmailSender().CreateService(ctx),
                ctx,
                clock,
                new AuditLogService(ctx, new HttpContextAccessor(), clock),
                currentUser,
                txLock);

            await handler.Handle(new ResolveReportCommand(reportId, ReportDecision.BanUser, "Violation confirmed"), CancellationToken.None);
        }

        // Case 1: ResolveReport loads Report.ReportedUser (Status=Active) into EF ChangeTracker, then blocks on
        // Users FOR NO KEY UPDATE while another transaction bans the target -> must reload and throw Conflict.
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            var user = await lockCtx.Users
                .FromSqlInterpolated($"SELECT * FROM \"Users\" WHERE \"Id\" = {targetBanned.Id} FOR UPDATE")
                .SingleAsync();
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);
            var resolvePid = new BackendPidCaptureInterceptor();

            var resolveTask = Task.Run(() => RunResolveReportWithPidAsync(report1.Id, resolvePid));
            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, blockerPid, () => [resolvePid.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), resolveTask);
                user.Ban();
                await lockCtx.SaveChangesAsync();
            }
            finally
            {
                await lockTx.CommitAsync();
            }

            await Assert.ThrowsAsync<ConflictException>(() => resolveTask.WaitAsync(TimeSpan.FromSeconds(15)));
        }

        // Case 2: ResolveReport loads Report.ReportedUser (Role=Student), then blocks on Users FOR NO KEY UPDATE
        // while another transaction promotes target to Admin -> must reload, detect role change, and throw Conflict.
        await using (var lockCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options))
        await using (var lockTx = await lockCtx.Database.BeginTransactionAsync())
        {
            await lockCtx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {targetPromoted.Id} FOR UPDATE");
            var blockerPid = await PostgresLockWaitHelper.GetBackendPidAsync(lockCtx);
            var resolvePid = new BackendPidCaptureInterceptor();

            var resolveTask = Task.Run(() => RunResolveReportWithPidAsync(report2.Id, resolvePid));
            try
            {
                await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                    Db, blockerPid, () => [resolvePid.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), resolveTask);
                await lockCtx.Users
                    .Where(u => u.Id == targetPromoted.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Admin));
            }
            finally
            {
                await lockTx.CommitAsync();
            }

            var ex = await Assert.ThrowsAsync<ConflictException>(() => resolveTask.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Contains("role changed", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var verifyCtx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        Assert.Equal(ReportStatus.Open, (await verifyCtx.Reports.AsNoTracking().SingleAsync(r => r.Id == report1.Id)).Status);
        Assert.Equal(ReportStatus.Open, (await verifyCtx.Reports.AsNoTracking().SingleAsync(r => r.Id == report2.Id)).Status);
        Assert.Equal(AccountStatus.Active, (await verifyCtx.Users.AsNoTracking().SingleAsync(u => u.Id == targetPromoted.Id)).Status);
    }
}
