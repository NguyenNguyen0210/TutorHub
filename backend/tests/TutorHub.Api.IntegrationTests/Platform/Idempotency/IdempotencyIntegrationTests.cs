using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using TutorHub.Api.Controllers;
using TutorHub.Api.Idempotency;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Payments.InitiatePayment;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;
using Xunit;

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
        (await verifyDb.WalletTransactions.CountAsync(t => t.ReferenceId == withdrawals[0].Id)).Should().Be(1);
    }

    [Fact]
    public async Task CommittedWithdrawal_RecoversBeforeFilterCompletes_OnlyForOwnerAndOperation()
    {
        var (owner, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db, availableBalance: 1_000_000m);
        var (other, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db, availableBalance: 1_000_000m);
        SetCurrentUser(owner.Id, owner.Role, isAuthenticated: true);
        const string endpoint = "/api/v1/wallets/me/withdrawals";
        var key = Guid.NewGuid().ToString();
        var store = Scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
        await store.TryAcquireAsync(key, owner.Id, endpoint, "hash", TimeSpan.FromHours(24));
        var withdrawal = await Sender.Send(
            new CreateWithdrawalCommand(200_000m, "Vietcombank", "VCB", "1234567890", "TEST TUTOR"));

        // Simulate a lost response: the handler committed but SaveCompletedAsync never ran.
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Add("Idempotency-Key", key);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(owner));
        async Task<RequestOutcome> Lookup(string path)
        {
            var response = await client.GetFromJsonAsync<ApiResponse<RequestOutcome>>(
                "/api/v1/idempotency/outcome?endpoint=" + path);
            return response!.Data!;
        }

        var applied = new RequestOutcome("applied", withdrawal.Id);
        (await Lookup(endpoint)).Should().Be(applied);
        (await Lookup("/api/v1/bookings")).Should().Be(new RequestOutcome("unknown"));
        (await client.GetAsync("/api/v1/idempotency/outcome?endpoint=/api/v1/admin/student-wallets/adjust"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await store.ReleaseFailedAsync(key, owner.Id);
        (await Lookup(endpoint)).Should().Be(applied);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(other));
        (await Lookup(endpoint)).Should().Be(new RequestOutcome("unknown"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(owner));
        owner.Ban();
        await Db.SaveChangesAsync();
        (await Lookup(endpoint)).Should().Be(applied);
        (await Db.Withdrawals.CountAsync(w => w.WalletId == withdrawal.WalletId)).Should().Be(1);
        (await Db.WalletTransactions.CountAsync(t => t.ReferenceId == withdrawal.Id)).Should().Be(1);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == withdrawal.WalletId))
            .AvailableBalance.Should().Be(800_000m);
    }

    [Fact]
    public async Task RolledBackReceipt_RequiresTerminalFailureBeforeRestart()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var userId = user.Id;
        var key = Guid.NewGuid().ToString();
        const string path = "/api/v1/bookings";
        var store = Scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
        Task<RequestOutcome> Lookup() => store.GetOutcomeAsync(userId, key, path, default);
        (await Lookup()).State.Should().Be("unknown");
        await store.TryAcquireAsync(key, userId, path, "hash", TimeSpan.FromHours(24));
        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            Db.CurrentRequest!.ResultId = Guid.NewGuid();
            await Db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        (await Lookup()).State.Should().Be("processing");
        await store.ReleaseFailedAsync(key, userId);
        (await Lookup()).State.Should().Be("notApplied");

        // A delayed writer cannot subsequently commit a receipt under the failed key.
        Db.CurrentRequest!.ResultId = Guid.NewGuid();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Db.SaveChangesAsync());
        (await Lookup()).State.Should().Be("notApplied");
    }

    [Theory]
    [InlineData("/api/v1/wallets/me/top-up/vnpay", 1)]
    [InlineData("/api/v1/payments/vnpay/create-url", 1)]
    [InlineData("/api/v1/wallets/me/withdrawals", 24)]
    public async Task ExpiredReceipt_SurvivesCleanup_WithoutReplayingData(string endpoint, int hours)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var owner = student.Id;
        SetCurrentUser(owner, UserRole.Student);
        var key = Guid.NewGuid().ToString();
        var store = Scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
        var ttl = TimeSpan.FromHours(hours);
        await store.TryAcquireAsync(key, owner, endpoint, "hash", ttl);
        var record = Db.CurrentRequest!;
        (record.ExpiresAt - record.CreatedAt).Should().Be(ttl);
        if (endpoint == "/api/v1/wallets/me/top-up/vnpay")
            await Sender.Send(new CreateVnPayTopUpCommand(150_000m, "127.0.0.1"));
        else if (endpoint == "/api/v1/payments/vnpay/create-url")
        {
            var booking = await SendAsync(new CreateBookingCommand(service.Id));
            await Sender.Send(new InitiatePaymentCommand(booking.Id, "127.0.0.1"));
        }
        else
        {
            record.ResultId = Guid.NewGuid();
            await Db.SaveChangesAsync();
        }
        var id = record.ResultId!.Value;
        id.Should().NotBeEmpty();
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            data = new { paymentUrl = "/bank", expireAt = DateTime.UtcNow.AddMinutes(10) }
        });
        await store.SaveCompletedAsync(key, owner, 200, "application/json", body);
        var valid = await store.GetOutcomeAsync(owner, key, endpoint, default);
        valid.PaymentUrl.Should().Be(hours == 1 ? "/bank" : null);
        if (endpoint == "/api/v1/wallets/me/top-up/vnpay")
        {
            var topUp = await Db.TopUpRequests.SingleAsync(t => t.Id == id);
            topUp.Confirm(admin.Id, DateTime.UtcNow);
            await Db.SaveChangesAsync();
            (await store.GetOutcomeAsync(owner, key, endpoint, default)).PaymentUrl.Should().BeNull();
        }

        await Db.IdempotencyRecords.Where(r => r.Id == record.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
        var job = new TutorHub.Infrastructure.Idempotency.IdempotencyCleanupJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TutorHub.Infrastructure.Idempotency.IdempotencyCleanupJob>.Instance);
        await job.PurgeExpiredRecordsAsync(default);
        (await Db.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Id == record.Id)).ResponseBody.Should().BeNull();
        (await store.GetOutcomeAsync(owner, key, endpoint, default)).Should().Be(new RequestOutcome("applied", id));
        (await store.TryAcquireAsync(key, owner, endpoint, "hash", ttl)).Status.Should().Be(IdempotencyStatus.Failed);

        await Db.IdempotencyRecords.Where(r => r.Id == record.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultId, (Guid?)null)
                .SetProperty(r => r.Status, IdempotencyRecordStatus.Failed));
        (await store.GetOutcomeAsync(owner, key, endpoint, default)).State.Should().Be("unknown");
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

public class IdempotentAttributeTests
{
    private static ActionExecutingContext CreateActionExecutingContext(HttpContext httpContext)
    {
        var actionContext = new ActionContext(
            httpContext,
            new RouteData(),
            new ActionDescriptor(),
            new ModelStateDictionary());

        return new ActionExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            new Dictionary<string, object?>(),
            new object());
    }

    [Fact]
    public async Task CreateBooking_WhenKeyIsMissing_ReturnsBadRequestBeforeExecutingAction()
    {
        var httpContext = new DefaultHttpContext();
        var context = CreateActionExecutingContext(httpContext);
        var nextExecuted = false;
        ActionExecutionDelegate next = () =>
        {
            nextExecuted = true;
            return Task.FromResult(new ActionExecutedContext(context, [], new object()));
        };

        var attribute = typeof(BookingsController).GetMethod(nameof(BookingsController.CreateBooking))!
            .GetCustomAttribute<IdempotentAttribute>();
        attribute.Should().NotBeNull();
        await attribute!.OnActionExecutionAsync(context, next);

        nextExecuted.Should().BeFalse();
        var result = context.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        result.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        result.Value.Should().BeAssignableTo<ApiResponse<object>>()
            .Which.Message.Should().Contain("required");
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenKeyExceeds128Characters_ReturnsBadRequest400()
    {
        // Arrange
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["Idempotency-Key"] = new string('x', 129);
        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();
        var nextExecuted = false;

        ActionExecutionDelegate next = () =>
        {
            nextExecuted = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), new object()));
        };

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        nextExecuted.Should().BeFalse();
        var badRequest = context.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        badRequest.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        var apiResponse = badRequest.Value.Should().BeAssignableTo<ApiResponse<object>>().Subject;
        apiResponse.Message.Should().Contain("Must be non-empty ASCII up to 128 characters");
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenStoreReturnsInFlight_ReturnsConflict409()
    {
        // Arrange
        var storeMock = new Mock<IIdempotencyStore>();
        storeMock.Setup(s => s.TryAcquireAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyAcquireResult(
                IdempotencyStatus.InFlight,
                ErrorMessage: "A request with the same Idempotency-Key is currently in progress."));

        var services = new ServiceCollection();
        services.AddSingleton(storeMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        httpContext.Request.Headers["Idempotency-Key"] = "KEY-INFLIGHT-TEST";
        httpContext.Request.Path = "/api/v1/bookings";

        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();
        var nextExecuted = false;

        ActionExecutionDelegate next = () =>
        {
            nextExecuted = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), new object()));
        };

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        nextExecuted.Should().BeFalse();
        var conflict = context.Result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflict.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var apiResponse = conflict.Value.Should().BeAssignableTo<ApiResponse<object>>().Subject;
        apiResponse.Message.Should().Contain("currently in progress");
        apiResponse.Code.Should().Be("IDEMPOTENCY_PROCESSING");
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenStoreReturnsPayloadMismatch_ReturnsUnprocessableEntity422()
    {
        // Arrange
        var storeMock = new Mock<IIdempotencyStore>();
        storeMock.Setup(s => s.TryAcquireAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyAcquireResult(
                IdempotencyStatus.PayloadMismatch,
                ErrorMessage: "Idempotency-Key has already been used with a different request payload."));

        var services = new ServiceCollection();
        services.AddSingleton(storeMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        httpContext.Request.Headers["Idempotency-Key"] = "KEY-MISMATCH-TEST";
        httpContext.Request.Path = "/api/v1/wallets/me/withdrawals";

        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();

        // Act
        await attribute.OnActionExecutionAsync(context, () => Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), new object())));

        // Assert
        var objectResult = context.Result.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        var apiResponse = objectResult.Value.Should().BeAssignableTo<ApiResponse<object>>().Subject;
        apiResponse.Message.Should().Contain("different request payload");
        apiResponse.Code.Should().Be("IDEMPOTENCY_PAYLOAD_MISMATCH");
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenStoreReturnsFailed_ReturnsConflict409WithoutExecutingHandler()
    {
        var storeMock = new Mock<IIdempotencyStore>();
        storeMock.Setup(s => s.TryAcquireAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyAcquireResult(
                IdempotencyStatus.Failed,
                ErrorMessage: "A previous request with this Idempotency-Key failed."));

        var services = new ServiceCollection();
        services.AddSingleton(storeMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        httpContext.Request.Headers["Idempotency-Key"] = "KEY-FAILED-TEST";
        httpContext.Request.Path = "/api/v1/wallets/me/withdrawals";

        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();
        var nextExecuted = false;

        await attribute.OnActionExecutionAsync(context, () =>
        {
            nextExecuted = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), new object()));
        });

        nextExecuted.Should().BeFalse();
        var conflictResult = context.Result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflictResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        conflictResult.Value.Should().BeAssignableTo<ApiResponse<object>>().Which.Code.Should().Be("IDEMPOTENCY_FAILED");
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenStoreReturnsCachedAvailable_ReturnsCachedContentAndReplayHeader()
    {
        // Arrange
        const string key = "KEY-CACHED-TEST";
        const string cachedJson = "{\"success\":true,\"bookingId\":\"test-id\"}";

        var storeMock = new Mock<IIdempotencyStore>();
        storeMock.Setup(s => s.TryAcquireAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyAcquireResult(
                IdempotencyStatus.CachedAvailable,
                CachedStatusCode: StatusCodes.Status201Created,
                CachedContentType: "application/json; charset=utf-8",
                CachedResponseBody: cachedJson));

        var services = new ServiceCollection();
        services.AddSingleton(storeMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        httpContext.Request.Headers["Idempotency-Key"] = key;
        httpContext.Request.Path = "/api/v1/bookings";

        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();
        var nextExecuted = false;

        ActionExecutionDelegate next = () =>
        {
            nextExecuted = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), new object()));
        };

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        nextExecuted.Should().BeFalse();
        httpContext.Response.Headers["Idempotency-Key"].ToString().Should().Be(key);
        httpContext.Response.Headers["Idempotency-Replay"].ToString().Should().Be("true");

        var contentResult = context.Result.Should().BeOfType<ContentResult>().Subject;
        contentResult.StatusCode.Should().Be(StatusCodes.Status201Created);
        contentResult.ContentType.Should().Be("application/json; charset=utf-8");
        contentResult.Content.Should().Be(cachedJson);
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenAcquiredAndActionSucceeds_SavesCompletedResult()
    {
        // Arrange
        const string key = "KEY-SUCCESS-TEST";

        var storeMock = new Mock<IIdempotencyStore>();
        storeMock.Setup(s => s.TryAcquireAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyAcquireResult(IdempotencyStatus.Acquired));

        var services = new ServiceCollection();
        services.AddSingleton(storeMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
        httpContext.Request.Headers["Idempotency-Key"] = key;
        httpContext.Request.Path = "/api/v1/bookings";

        var context = CreateActionExecutingContext(httpContext);
        var attribute = new IdempotentAttribute();

        ActionExecutionDelegate next = () =>
        {
            var executed = new ActionExecutedContext(context, new List<IFilterMetadata>(), new object())
            {
                Result = new ObjectResult(ApiResponse<string>.SuccessResult("ok", "success"))
                {
                    StatusCode = StatusCodes.Status200OK
                }
            };
            return Task.FromResult(executed);
        };

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        httpContext.Response.Headers["Idempotency-Key"].ToString().Should().Be(key);
        storeMock.Verify(s => s.SaveCompletedAsync(
            key,
            It.IsAny<Guid?>(),
            StatusCodes.Status200OK,
            It.IsAny<string>(),
            It.Is<string>(body => body.Contains("success")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RequestFingerprintHelper_WithSameData_ProducesSameHash()
    {
        // Arrange
        var context1 = new DefaultHttpContext();
        context1.Request.Method = "POST";
        context1.Request.Path = "/api/v1/bookings";
        var body1 = "{\"price\":100000}";
        context1.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body1));

        var context2 = new DefaultHttpContext();
        context2.Request.Method = "POST";
        context2.Request.Path = "/api/v1/bookings";
        var body2 = "{\"price\":100000}";
        context2.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body2));

        var userId = Guid.NewGuid();

        // Act
        var hash1 = await RequestFingerprintHelper.ComputeHashAsync(context1.Request, userId);
        var hash2 = await RequestFingerprintHelper.ComputeHashAsync(context2.Request, userId);

        // Assert
        hash1.Should().NotBeNullOrWhiteSpace();
        hash1.Should().Be(hash2);
    }

    [Fact]
    public async Task RequestFingerprintHelper_WithDifferentBody_ProducesDifferentHash()
    {
        // Arrange
        var context1 = new DefaultHttpContext();
        context1.Request.Method = "POST";
        context1.Request.Path = "/api/v1/bookings";
        context1.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"price\":100000}"));

        var context2 = new DefaultHttpContext();
        context2.Request.Method = "POST";
        context2.Request.Path = "/api/v1/bookings";
        context2.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"price\":500000}"));

        var userId = Guid.NewGuid();

        // Act
        var hash1 = await RequestFingerprintHelper.ComputeHashAsync(context1.Request, userId);
        var hash2 = await RequestFingerprintHelper.ComputeHashAsync(context2.Request, userId);

        // Assert
        hash1.Should().NotBe(hash2);
    }

    [Fact]
    public async Task RequestFingerprintHelper_WithDifferentQueryString_ProducesDifferentHash()
    {
        var context1 = new DefaultHttpContext();
        context1.Request.Method = "POST";
        context1.Request.Path = "/api/v1/payments";
        context1.Request.QueryString = new QueryString("?mode=fast");

        var context2 = new DefaultHttpContext();
        context2.Request.Method = "POST";
        context2.Request.Path = "/api/v1/payments";
        context2.Request.QueryString = new QueryString("?mode=full");

        var userId = Guid.NewGuid();

        var hash1 = await RequestFingerprintHelper.ComputeHashAsync(context1.Request, userId);
        var hash2 = await RequestFingerprintHelper.ComputeHashAsync(context2.Request, userId);

        hash1.Should().NotBe(hash2);
    }

    [Fact]
    public async Task RequestFingerprintHelper_WithReorderedJsonProperties_ProducesSameHash()
    {
        var context1 = new DefaultHttpContext();
        context1.Request.Method = "POST";
        context1.Request.Path = "/api/v1/bookings";
        context1.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1,\"b\":{\"x\":10,\"y\":20}}"));

        var context2 = new DefaultHttpContext();
        context2.Request.Method = "POST";
        context2.Request.Path = "/api/v1/bookings";
        context2.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\n  \"b\": { \"y\": 20, \"x\": 10 },\n  \"a\": 1\n}"));

        var userId = Guid.NewGuid();

        var hash1 = await RequestFingerprintHelper.ComputeHashAsync(context1.Request, userId);
        var hash2 = await RequestFingerprintHelper.ComputeHashAsync(context2.Request, userId);

        hash1.Should().Be(hash2);
    }
}
