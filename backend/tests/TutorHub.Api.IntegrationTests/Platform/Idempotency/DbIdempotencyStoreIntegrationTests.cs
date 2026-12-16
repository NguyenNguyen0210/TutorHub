using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Real PostgreSQL integration tests for <see cref="IIdempotencyStore"/> and
/// end-to-end HTTP idempotency under concurrency (verifying SQLSTATE 23505,
/// NULLS NOT DISTINCT, ExecuteUpdateAsync guards, and business ledger invariants).
/// </summary>
public class DbIdempotencyStoreIntegrationTests(IntegrationWebApplicationFactory factory)
    : IntegrationTestBase(factory)
{
    [Fact]
    public async Task TryAcquireAsync_With30ConcurrentRequestsSameKey_OnlyOneAcquires()
    {
        var key = $"conc-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();
        var hash = "a1b2c3d4e5f6";
        var ttl = TimeSpan.FromHours(24);

        var tasks = Enumerable.Range(0, 30).Select(async _ =>
        {
            using var scope = Factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            return await store.TryAcquireAsync(key, userId, "/api/v1/wallets/me/withdrawals", hash, ttl);
        });

        var results = await Task.WhenAll(tasks);

        results.Count(r => r.Status == IdempotencyStatus.Acquired).Should().Be(1);
        results.Count(r => r.Status == IdempotencyStatus.InFlight).Should().Be(29);
    }

    [Fact]
    public async Task EndToEnd_ConcurrentWithdrawalsWithSameKey_CreateSingleWithdrawalAndDebitOnce()
    {
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db, availableBalance: 1_000_000m);
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(tutorUser);
        SetCurrentUser(tutorUser.Id, tutorUser.Role, isAuthenticated: true);

        var idempotencyKey = Guid.NewGuid().ToString();
        var payload = new
        {
            amount = 200_000m,
            bankName = "Vietcombank",
            bankCode = "VCB",
            accountNumber = "1234567890",
            accountHolderName = "INTEGRATION TUTOR",
            note = "Concurrent test withdrawal"
        };

        var tasks = Enumerable.Range(0, 20).Select(async _ =>
        {
            using var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            client.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);
            using var response = await client.PostAsJsonAsync("/api/v1/wallets/me/withdrawals", payload);
            return response.StatusCode;
        });

        var statusCodes = await Task.WhenAll(tasks);

        statusCodes.Should().Contain(HttpStatusCode.Created);
        statusCodes.Should().OnlyContain(code =>
            code == HttpStatusCode.Created || code == HttpStatusCode.Conflict);

        using var verifyScope = Factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();

        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.UserId == tutorUser.Id);
        var withdrawals = await verifyDb.Withdrawals.AsNoTracking()
            .Where(w => w.WalletId == wallet.Id)
            .ToListAsync();

        // Client lost the original 201. A later retry must return the same withdrawal.
        using var retry = Factory.CreateClient();
        retry.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        retry.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);
        using var replay = await retry.PostAsJsonAsync("/api/v1/wallets/me/withdrawals", payload);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.Headers.GetValues("Idempotency-Replay").Should().ContainSingle().Which.Should().Be("true");
        withdrawals.Should().ContainSingle();
        (await replay.Content.ReadAsStringAsync()).Should().Contain(withdrawals[0].Id.ToString());
        (await verifyDb.Withdrawals.CountAsync(w => w.WalletId == wallet.Id)).Should().Be(1);
        withdrawals[0].Amount.Should().Be(200_000m);
        wallet.AvailableBalance.Should().Be(800_000m);
        wallet.WithdrawingBalance.Should().Be(200_000m);
    }

    [Fact]
    public async Task TryAcquireAsync_AfterSaveCompleted_ReplaysCachedResponse()
    {
        var key = $"replay-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();
        var hash = "replay-hash";

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var first = await store.TryAcquireAsync(key, userId, "/api/v1/bookings", hash, TimeSpan.FromHours(24));
            first.Status.Should().Be(IdempotencyStatus.Acquired);
            await store.SaveCompletedAsync(key, userId, 201, "application/json", "{\"ok\":true}");
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var retry = await store.TryAcquireAsync(key, userId, "/api/v1/bookings", hash, TimeSpan.FromHours(24));
            retry.Status.Should().Be(IdempotencyStatus.CachedAvailable);
            retry.CachedStatusCode.Should().Be(201);
            retry.CachedContentType.Should().Be("application/json");
            retry.CachedResponseBody.Should().Be("{\"ok\":true}");
        }
    }

    [Fact]
    public async Task TryAcquireAsync_WithDifferentPayload_ReturnsPayloadMismatch()
    {
        var key = $"mismatch-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            await store.TryAcquireAsync(key, userId, "/api/v1/bookings", "hash-A", TimeSpan.FromHours(24));
            await store.SaveCompletedAsync(key, userId, 200, "application/json", "{}");
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var mismatch = await store.TryAcquireAsync(key, userId, "/api/v1/bookings", "hash-B", TimeSpan.FromHours(24));
            mismatch.Status.Should().Be(IdempotencyStatus.PayloadMismatch);
        }
    }

    [Fact]
    public async Task TryAcquireAsync_IsolatesKeysByUserId_AndEnforcesNullsNotDistinct()
    {
        var sharedKey = $"iso-{Guid.NewGuid():N}";
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var resA = await store.TryAcquireAsync(sharedKey, userA, "/api/v1/bookings", "hash-1", TimeSpan.FromHours(24));
            var resB = await store.TryAcquireAsync(sharedKey, userB, "/api/v1/bookings", "hash-1", TimeSpan.FromHours(24));
            resA.Status.Should().Be(IdempotencyStatus.Acquired);
            resB.Status.Should().Be(IdempotencyStatus.Acquired);
        }

        // Anonymous (UserId == null) must also collide via NULLS NOT DISTINCT
        var anonKey = $"anon-{Guid.NewGuid():N}";
        var anonTasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            using var scope = Factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            return await store.TryAcquireAsync(anonKey, null, "/api/v1/test", "anon-hash", TimeSpan.FromHours(1));
        });
        var anonResults = await Task.WhenAll(anonTasks);
        anonResults.Count(r => r.Status == IdempotencyStatus.Acquired).Should().Be(1);
        anonResults.Count(r => r.Status == IdempotencyStatus.InFlight).Should().Be(9);
    }

    [Fact]
    public async Task TryAcquireAsync_NeverBlindlyReacquiresFailedOrExpiredProcessing()
    {
        var failedKey = $"failed-{Guid.NewGuid():N}";
        var processingKey = $"proc-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();

        // Seed an expired Processing record and a Failed record directly
        var past = DateTime.UtcNow.AddDays(-2);
        Db.IdempotencyRecords.AddRange(
            new IdempotencyRecord
            {
                Id = Guid.NewGuid(),
                Key = failedKey,
                UserId = userId,
                Endpoint = "/api/v1/wallets/me/withdrawals",
                RequestHash = "h1",
                Status = IdempotencyRecordStatus.Failed,
                CreatedAt = past,
                ExpiresAt = past.AddHours(24)
            },
            new IdempotencyRecord
            {
                Id = Guid.NewGuid(),
                Key = processingKey,
                UserId = userId,
                Endpoint = "/api/v1/wallets/me/withdrawals",
                RequestHash = "h2",
                Status = IdempotencyRecordStatus.Processing,
                CreatedAt = past,
                ExpiresAt = past.AddHours(24)
            });
        await Db.SaveChangesAsync();

        using var scope = Factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();

        var failedRetry = await store.TryAcquireAsync(failedKey, userId, "/api/v1/wallets/me/withdrawals", "h1", TimeSpan.FromHours(24));
        failedRetry.Status.Should().Be(IdempotencyStatus.Failed);

        var processingRetry = await store.TryAcquireAsync(processingKey, userId, "/api/v1/wallets/me/withdrawals", "h2", TimeSpan.FromHours(24));
        processingRetry.Status.Should().Be(IdempotencyStatus.InFlight);
    }

    [Fact]
    public async Task SaveCompletedAsync_DoesNotOverwriteAlreadyCompletedOrFailedRecord()
    {
        var key = $"guard-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();

        using (var scope = Factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            await store.TryAcquireAsync(key, userId, "/api/v1/bookings", "h", TimeSpan.FromHours(24));
            await store.SaveCompletedAsync(key, userId, 201, "application/json", "{\"original\":true}");
            // Second SaveCompletedAsync must be ignored because Status != Processing
            await store.SaveCompletedAsync(key, userId, 500, "application/json", "{\"overwritten\":true}");
        }

        var record = await Db.IdempotencyRecords.AsNoTracking()
            .SingleAsync(r => r.Key == key && r.UserId == userId);
        record.ResponseStatusCode.Should().Be(201);
        record.ResponseBody.Should().Be("{\"original\":true}");
    }

    [Fact]
    public async Task TryAcquireAsync_DoesNotSwallowNonUniqueDbUpdateException()
    {
        var key = $"toolong-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();
        var oversizedEndpoint = "/" + new string('x', 300); // exceeds varchar(256)

        using var scope = Factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();

        var act = async () => await store.TryAcquireAsync(key, userId, oversizedEndpoint, "hash", TimeSpan.FromHours(1));
        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task CleanupQuery_DeletesOnlyExpiredCompletedRecords_PreservingProcessingAndFailed()
    {
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var expired = now.AddHours(-2);

        var completedExpired = new IdempotencyRecord
        {
            Id = Guid.NewGuid(), Key = $"c-exp-{Guid.NewGuid():N}", UserId = userId,
            Endpoint = "/api/v1/test", RequestHash = "h", Status = IdempotencyRecordStatus.Completed,
            CreatedAt = expired.AddHours(-24), ExpiresAt = expired
        };
        var processingExpired = new IdempotencyRecord
        {
            Id = Guid.NewGuid(), Key = $"p-exp-{Guid.NewGuid():N}", UserId = userId,
            Endpoint = "/api/v1/test", RequestHash = "h", Status = IdempotencyRecordStatus.Processing,
            CreatedAt = expired.AddHours(-24), ExpiresAt = expired
        };
        var failedExpired = new IdempotencyRecord
        {
            Id = Guid.NewGuid(), Key = $"f-exp-{Guid.NewGuid():N}", UserId = userId,
            Endpoint = "/api/v1/test", RequestHash = "h", Status = IdempotencyRecordStatus.Failed,
            CreatedAt = expired.AddHours(-24), ExpiresAt = expired
        };

        Db.IdempotencyRecords.AddRange(completedExpired, processingExpired, failedExpired);
        await Db.SaveChangesAsync();

        var ids = new[] { completedExpired.Id, processingExpired.Id, failedExpired.Id };
        await Db.IdempotencyRecords
            .Where(r => ids.Contains(r.Id) && r.Status == IdempotencyRecordStatus.Completed && r.ExpiresAt <= now)
            .ExecuteDeleteAsync();

        var remaining = await Db.IdempotencyRecords.AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => r.Id)
            .ToListAsync();

        remaining.Should().BeEquivalentTo([processingExpired.Id, failedExpired.Id]);
    }
}
