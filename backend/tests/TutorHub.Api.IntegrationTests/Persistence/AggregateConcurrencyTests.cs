using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Reviews.AdminModerateReview;
using TutorHub.Application.Features.Reviews.CreateEnrollmentReview;
using TutorHub.Application.Features.Tutors.GetMyProfile;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.Users.BanUser;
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
        var currentUser = new TestCurrentUserService();
        currentUser.Set(admin.Id, UserRole.Admin);

        var handler = new BanUserCommandHandler(
            ctx,
            clock,
            new AuditLogService(ctx, new HttpContextAccessor(), clock),
            currentUser);

        var result = await handler.Handle(new BanUserCommand(student.Id, "Policy violation"), CancellationToken.None);
        Assert.Equal(AccountStatus.Banned, result.Status);

        var allCommands = recorder.Commands.ToList();
        var userSelectQueries = allCommands.Count(sql =>
            sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("\"Users\"", StringComparison.Ordinal));

        Assert.True(
            userSelectQueries <= 3,
            $"Expected at most 3 SELECT statements against \"Users\" for regular-user BanUser, but recorded {userSelectQueries} (total SQL={allCommands.Count}).");
        Assert.True(
            allCommands.Count <= 5,
            $"Expected at most 5 total SQL commands for regular-user BanUser, but recorded {allCommands.Count} (Users SELECT={userSelectQueries}).");
    }
}
