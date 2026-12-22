using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

public class PostgresLockWaitHelperTests : IntegrationTestBase
{
    public PostgresLockWaitHelperTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private async Task<(User Row1, User Row2)> SeedTwoUsersAsync()
    {
        var row1 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"lockrow1_{Guid.NewGuid():N}@test.local",
            PasswordHash = "hash",
            FullName = "Lock Row 1",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        var row2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"lockrow2_{Guid.NewGuid():N}@test.local",
            PasswordHash = "hash",
            FullName = "Lock Row 2",
            Role = UserRole.Student,
            Status = AccountStatus.Active
        };
        Db.Users.AddRange(row1, row2);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return (row1, row2);
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task UnrelatedLockWait_AOnRow1_XOnRow2_BWaitingOnX_NeverReportsBWaitingOnA()
    {
        var (row1, row2) = await SeedTwoUsersAsync();
        var connString = Db.Database.GetConnectionString()!;

        await using var ctxA = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var ctxX = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var txA = await ctxA.Database.BeginTransactionAsync();
        await using var txX = await ctxX.Database.BeginTransactionAsync();

        var pidBInterceptor = new BackendPidCaptureInterceptor();
        Task? taskB = null;

        try
        {
            // A locks row 1; X locks row 2.
            await ctxA.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row1.Id} FOR UPDATE");
            await ctxX.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row2.Id} FOR UPDATE");
            var pidA = await PostgresLockWaitHelper.GetBackendPidAsync(ctxA);
            var pidX = await PostgresLockWaitHelper.GetBackendPidAsync(ctxX);

            // B waits on row 2 (held by X, NOT A).
            taskB = Task.Run(async () =>
            {
                await using var ctxB = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(pidBInterceptor)
                        .Options);
                await using var txB = await ctxB.Database.BeginTransactionAsync();
                await ctxB.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row2.Id} FOR UPDATE");
                await txB.CommitAsync();
            });

            // Confirm B is genuinely blocked by X.
            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db, pidX, () => [pidBInterceptor.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), taskB);

            var pidB = pidBInterceptor.CurrentPid;
            pidB.Should().BeGreaterThan(0);

            // Helper MUST NOT report B as waiting on A!
            var blockedByA = await PostgresLockWaitHelper.GetBlockedPidsByBlockerAsync(Db, pidA);
            blockedByA.Should().NotContain(pidB);

            var falsePositiveCheck = () => PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db, pidA, [pidB], timeout: TimeSpan.FromMilliseconds(300), taskB);
            var ex = await falsePositiveCheck.Should().ThrowAsync<TimeoutException>();
            ex.Which.Message.Should().Contain(pidA.ToString());
            ex.Which.Message.Should().Contain(pidB.ToString());
            ex.Which.Message.Should().Contain($"blockers={pidX}");
        }
        finally
        {
            await txX.CommitAsync();
            await txA.CommitAsync();
            if (taskB is not null)
            {
                await taskB.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task DirectAndQueuedWaiters_BWaitingOnA_AndCQueuedBehindB_AreBothDetectedForA()
    {
        var (row1, _) = await SeedTwoUsersAsync();
        var connString = Db.Database.GetConnectionString()!;

        await using var ctxA = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options);
        await using var txA = await ctxA.Database.BeginTransactionAsync();

        var pidBInterceptor = new BackendPidCaptureInterceptor();
        var pidCInterceptor = new BackendPidCaptureInterceptor();
        Task? taskB = null;
        Task? taskC = null;

        try
        {
            await ctxA.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row1.Id} FOR UPDATE");
            var pidA = await PostgresLockWaitHelper.GetBackendPidAsync(ctxA);

            taskB = Task.Run(async () =>
            {
                await using var ctxB = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(pidBInterceptor)
                        .Options);
                await using var txB = await ctxB.Database.BeginTransactionAsync();
                await ctxB.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row1.Id} FOR UPDATE");
                await txB.CommitAsync();
            });

            // 1. Direct wait: B waits on A.
            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db, pidA, () => [pidBInterceptor.CurrentPid], expectedWaiterCount: 1, timeout: TimeSpan.FromSeconds(10), taskB);

            // 2. Queued / indirect wait: C queues behind B on the same row locked by A.
            taskC = Task.Run(async () =>
            {
                await using var ctxC = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(connString)
                        .AddInterceptors(pidCInterceptor)
                        .Options);
                await using var txC = await ctxC.Database.BeginTransactionAsync();
                await ctxC.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Users\" WHERE \"Id\" = {row1.Id} FOR UPDATE");
                await txC.CommitAsync();
            });

            await PostgresLockWaitHelper.WaitForWaitersBlockedByAsync(
                Db,
                pidA,
                () => [pidBInterceptor.CurrentPid, pidCInterceptor.CurrentPid],
                expectedWaiterCount: 2,
                timeout: TimeSpan.FromSeconds(10),
                taskB,
                taskC);

            var blockedByA = await PostgresLockWaitHelper.GetBlockedPidsByBlockerAsync(Db, pidA);
            blockedByA.Should().Contain(pidBInterceptor.CurrentPid);
            blockedByA.Should().Contain(pidCInterceptor.CurrentPid);
        }
        finally
        {
            await txA.CommitAsync();
            if (taskB is not null) await taskB.WaitAsync(TimeSpan.FromSeconds(10));
            if (taskC is not null) await taskC.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task WaitForBlockedBy_WhenTaskFaultsEarly_PropagatesImmediatelyWithoutWaitingTimeout()
    {
        var pidSelf = await PostgresLockWaitHelper.GetBackendPidAsync(Db);
        var failingTask = Task.Run(() => throw new InvalidOperationException("Boom before lock"));

        var act = () => PostgresLockWaitHelper.WaitForBlockedByAsync(
            Db, pidSelf, minimumWaiters: 1, timeout: TimeSpan.FromSeconds(10), failingTask);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithInnerException<InvalidOperationException>()
            .WithMessage("Boom before lock");
    }
}
