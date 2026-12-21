using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Application.Features.TutorApplications.ResubmitTutorApplication;
using TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

public class TutorApplicationConcurrencyTests : IntegrationTestBase
{
    public TutorApplicationConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task ConcurrentSubmits_ForSameUser_EnforceSingleActiveApplicationViaUniqueIndex()
    {
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"applicant_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Applicant Tutor",
            Role = UserRole.Tutor,
            Status = AccountStatus.Active
        };
        Db.Users.Add(tutorUser);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        async Task<bool> TrySubmitAsync(string suffix)
        {
            try
            {
                await SendAsync(new SubmitTutorApplicationCommand(
                    Bio: $"Experienced math tutor ({suffix}) with structured lesson plans.",
                    Education: "B.Sc. Mathematics",
                    ExperienceYears: 4));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(i => TrySubmitAsync($"attempt-{i}")));

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(3, results.Count(ok => !ok));

        var activeCount = await Db.TutorApplications.AsNoTracking()
            .CountAsync(a => a.UserId == tutorUser.Id &&
                (a.Status == TutorApplicationStatus.Pending || a.Status == TutorApplicationStatus.Approved));
        Assert.Equal(1, activeCount);
    }

    [Fact]
    public async Task ConcurrentResubmits_AfterRejection_PreserveHistoryAndAllowOnlyOnePending()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"resubmit_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Resubmit Tutor",
            Role = UserRole.Tutor,
            Status = AccountStatus.Active
        };
        Db.Users.Add(tutorUser);
        var rejected = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            Bio = "Initial application",
            Education = "B.Sc.",
            ExperienceYears = 2,
            SubmittedAt = DateTime.UtcNow.AddDays(-2)
        };
        rejected.Reject("Please add credentials.", admin.Id);
        Db.TutorApplications.Add(rejected);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        async Task<bool> TryResubmitAsync(string suffix)
        {
            try
            {
                await SendAsync(new ResubmitTutorApplicationCommand(
                    Bio: $"Updated tutor bio ({suffix}) with verified degree.",
                    Education: "M.Sc. Mathematics",
                    ExperienceYears: 4));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(TryResubmitAsync("A"), TryResubmitAsync("B"));

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(1, results.Count(ok => !ok));

        var apps = await Db.TutorApplications.AsNoTracking()
            .Where(a => a.UserId == tutorUser.Id)
            .ToListAsync();
        Assert.Equal(2, apps.Count);
        Assert.Equal(1, apps.Count(a => a.Status == TutorApplicationStatus.Rejected));
        Assert.Equal(1, apps.Count(a => a.Status == TutorApplicationStatus.Pending));
    }

    [Fact]
    public async Task ConcurrentApproveAndReject_SameApplication_OnlyOneSucceeds()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"race_admin_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Race Candidate",
            Role = UserRole.Tutor,
            Status = AccountStatus.Active
        };
        Db.Users.Add(tutorUser);
        var pending = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            Bio = "Strong teaching background.",
            Education = "B.Ed.",
            ExperienceYears = 3,
            SubmittedAt = DateTime.UtcNow.AddHours(-1)
        };
        Db.TutorApplications.Add(pending);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(admin.Id, UserRole.Admin);

        async Task<bool> TryApproveAsync()
        {
            try
            {
                await SendAsync(new ApproveTutorApplicationCommand(pending.Id));
                return true;
            }
            catch (Exception ex) when (ex is ConflictException or InvalidOperationException)
            {
                return false;
            }
        }

        async Task<bool> TryRejectAsync()
        {
            try
            {
                await SendAsync(new RejectTutorApplicationCommand(pending.Id, "Incomplete certificates."));
                return true;
            }
            catch (Exception ex) when (ex is ConflictException or InvalidOperationException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(TryApproveAsync(), TryRejectAsync());

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(1, results.Count(ok => !ok));

        var finalApp = await Db.TutorApplications.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        var profileCount = await Db.TutorProfiles.AsNoTracking().CountAsync(p => p.UserId == tutorUser.Id);

        if (finalApp.Status == TutorApplicationStatus.Approved)
        {
            Assert.Equal(1, profileCount);
        }
        else
        {
            Assert.Equal(TutorApplicationStatus.Rejected, finalApp.Status);
            Assert.Equal(0, profileCount);
        }
    }

    [Fact]
    public async Task MergedPartialUniqueIndex_RejectsPendingWhenApprovedAlreadyExists()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        var approved = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = tutor.UserId,
            Bio = "Approved tutor bio",
            Education = "B.Sc.",
            ExperienceYears = 3,
            SubmittedAt = DateTime.UtcNow.AddDays(-5)
        };
        approved.Approve(admin.Id);
        Db.TutorApplications.Add(approved);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var duplicateActive = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = tutor.UserId,
            Bio = "Duplicate active attempt",
            Education = "B.Sc.",
            ExperienceYears = 3,
            SubmittedAt = DateTime.UtcNow
        };
        Db.TutorApplications.Add(duplicateActive);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pg.SqlState);
        Assert.Equal(DbUpdateExceptionExtensions.TutorApplicationsActivePerUserIndex, pg.ConstraintName);
    }

    [Fact]
    public async Task Barriered_ApproveVsApprove_BothReadPending_OnlyOneCommitsAndCreatesArtifacts()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var applicant = new User
        {
            Id = Guid.NewGuid(),
            Email = $"opt_approve_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Optimistic Applicant",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.Add(applicant);
        var pending = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = applicant.Id,
            Bio = "Math tutor with 5 years experience.",
            Education = "M.Sc. Mathematics",
            ExperienceYears = 5,
            SubmittedAt = DateTime.UtcNow.AddHours(-1)
        };
        Db.TutorApplications.Add(pending);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var clock = Scope.ServiceProvider.GetRequiredService<IClock>();
        var gateA = new SaveChangesGateInterceptor();
        var gateB = new SaveChangesGateInterceptor();
        var emailsA = new RecordingEmailSender();
        var emailsB = new RecordingEmailSender();

        async Task<bool> RunApproveAsync(SaveChangesGateInterceptor gate, RecordingEmailSender emails)
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(gate)
                .Options;
            await using var ctx = new AppDbContext(opts, clock: clock);
            var actor = new TestCurrentUserService();
            actor.Set(admin.Id, UserRole.Admin);
            var handler = new ApproveTutorApplicationCommandHandler(
                emails.CreateService(ctx),
                ctx,
                clock,
                actor,
                new AuditLogService(ctx, new HttpContextAccessor(), clock));
            try
            {
                await handler.Handle(new ApproveTutorApplicationCommand(pending.Id), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var taskA = Task.Run(() => RunApproveAsync(gateA, emailsA));
        var taskB = Task.Run(() => RunApproveAsync(gateB, emailsB));

        // Prove both handlers read Pending from PostgreSQL before either attempts SaveChangesAsync.
        await Task.WhenAll(gateA.Arrived, gateB.Arrived).WaitAsync(TimeSpan.FromSeconds(10));
        gateA.Release();
        gateB.Release();

        var outcomes = await Task.WhenAll(taskA, taskB).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(1, outcomes.Count(ok => ok));
        Assert.Equal(1, outcomes.Count(ok => !ok));

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var finalApp = await verifyCtx.TutorApplications.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        var finalUser = await verifyCtx.Users.AsNoTracking().SingleAsync(u => u.Id == applicant.Id);
        Assert.Equal(TutorApplicationStatus.Approved, finalApp.Status);
        Assert.Equal(UserRole.Tutor, finalUser.Role);
        Assert.Equal(1, await verifyCtx.TutorProfiles.AsNoTracking().CountAsync(p => p.UserId == applicant.Id));
        Assert.Equal(1, await verifyCtx.Wallets.AsNoTracking().CountAsync(w => w.UserId == applicant.Id));
        Assert.Equal(1, await verifyCtx.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == pending.Id.ToString() && a.Action == "TutorApplicationApproved"));
        Assert.Equal(1, await verifyCtx.Notifications.AsNoTracking().CountAsync(n =>
            n.UserId == applicant.Id && n.Type == "TutorApplicationApproved"));
        Assert.Equal(1, emailsA.Sent.Count + emailsB.Sent.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Barriered_ApproveVsReject_LoserRollsBackAllSideEffectsAndDoesNotPromoteRoleWhenRejectWins(bool rejectCommitsFirst)
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var applicant = new User
        {
            Id = Guid.NewGuid(),
            Email = $"opt_race_{Guid.NewGuid():N}@test.com",
            PasswordHash = "hash",
            FullName = "Race Student",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.Add(applicant);
        var pending = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = applicant.Id,
            Bio = "Physics tutor.",
            Education = "B.Sc. Physics",
            ExperienceYears = 3,
            SubmittedAt = DateTime.UtcNow.AddHours(-1)
        };
        Db.TutorApplications.Add(pending);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var clock = Scope.ServiceProvider.GetRequiredService<IClock>();
        var approveGate = new SaveChangesGateInterceptor();
        var rejectGate = new SaveChangesGateInterceptor();
        var approveEmails = new RecordingEmailSender();
        var rejectEmails = new RecordingEmailSender();

        var approveTask = Task.Run(async () =>
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(approveGate)
                .Options;
            await using var ctx = new AppDbContext(opts, clock: clock);
            var actor = new TestCurrentUserService();
            actor.Set(admin.Id, UserRole.Admin);
            var handler = new ApproveTutorApplicationCommandHandler(
                approveEmails.CreateService(ctx),
                ctx,
                clock,
                actor,
                new AuditLogService(ctx, new HttpContextAccessor(), clock));
            try
            {
                await handler.Handle(new ApproveTutorApplicationCommand(pending.Id), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        });

        var rejectTask = Task.Run(async () =>
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(rejectGate)
                .Options;
            await using var ctx = new AppDbContext(opts, clock: clock);
            var actor = new TestCurrentUserService();
            actor.Set(admin.Id, UserRole.Admin);
            var handler = new RejectTutorApplicationCommandHandler(
                rejectEmails.CreateService(ctx),
                ctx,
                actor,
                new AuditLogService(ctx, new HttpContextAccessor(), clock));
            try
            {
                await handler.Handle(new RejectTutorApplicationCommand(pending.Id, "Missing verified certificate."), CancellationToken.None);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        });

        // Both handlers read Status = Pending and reached SaveChangesAsync.
        await Task.WhenAll(approveGate.Arrived, rejectGate.Arrived).WaitAsync(TimeSpan.FromSeconds(10));

        bool approveSucceeded;
        bool rejectSucceeded;
        if (rejectCommitsFirst)
        {
            rejectGate.Release();
            rejectSucceeded = await rejectTask.WaitAsync(TimeSpan.FromSeconds(10));
            approveGate.Release();
            approveSucceeded = await approveTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            approveGate.Release();
            approveSucceeded = await approveTask.WaitAsync(TimeSpan.FromSeconds(10));
            rejectGate.Release();
            rejectSucceeded = await rejectTask.WaitAsync(TimeSpan.FromSeconds(10));
        }

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        var finalApp = await verifyCtx.TutorApplications.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        var finalUser = await verifyCtx.Users.AsNoTracking().SingleAsync(u => u.Id == applicant.Id);
        var profiles = await verifyCtx.TutorProfiles.AsNoTracking().CountAsync(p => p.UserId == applicant.Id);
        var wallets = await verifyCtx.Wallets.AsNoTracking().CountAsync(w => w.UserId == applicant.Id);
        var approvedAudits = await verifyCtx.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == pending.Id.ToString() && a.Action == "TutorApplicationApproved");
        var rejectedAudits = await verifyCtx.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == pending.Id.ToString() && a.Action == "TutorApplicationRejected");
        var approvedNotifs = await verifyCtx.Notifications.AsNoTracking().CountAsync(n =>
            n.UserId == applicant.Id && n.Type == "TutorApplicationApproved");
        var rejectedNotifs = await verifyCtx.Notifications.AsNoTracking().CountAsync(n =>
            n.UserId == applicant.Id && n.Type == "TutorApplicationRejected");

        if (rejectCommitsFirst)
        {
            Assert.True(rejectSucceeded);
            Assert.False(approveSucceeded);
            Assert.Equal(TutorApplicationStatus.Rejected, finalApp.Status);
            Assert.Equal(UserRole.Student, finalUser.Role);
            Assert.Equal(0, profiles);
            Assert.Equal(0, wallets);
            Assert.Equal(0, approvedAudits);
            Assert.Equal(1, rejectedAudits);
            Assert.Equal(0, approvedNotifs);
            Assert.Equal(1, rejectedNotifs);
            Assert.Empty(approveEmails.Sent);
            Assert.Single(rejectEmails.Sent);
        }
        else
        {
            Assert.True(approveSucceeded);
            Assert.False(rejectSucceeded);
            Assert.Equal(TutorApplicationStatus.Approved, finalApp.Status);
            Assert.Equal(UserRole.Tutor, finalUser.Role);
            Assert.Equal(1, profiles);
            Assert.Equal(1, wallets);
            Assert.Equal(1, approvedAudits);
            Assert.Equal(0, rejectedAudits);
            Assert.Equal(1, approvedNotifs);
            Assert.Equal(0, rejectedNotifs);
            Assert.Single(approveEmails.Sent);
            Assert.Empty(rejectEmails.Sent);
        }
    }
}
