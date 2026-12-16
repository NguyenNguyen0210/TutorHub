using Microsoft.EntityFrameworkCore;
using Npgsql;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Application.Features.TutorApplications.ResubmitTutorApplication;
using TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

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
}
