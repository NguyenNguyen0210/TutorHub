using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Authentication.Passwords;

namespace TutorHub.Api.IntegrationTests;

public class AuthSecurityHardeningTests : IntegrationTestBase
{
    public AuthSecurityHardeningTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task ConcurrentRegistrations_WithDifferentEmailCasing_EnforceCaseInsensitiveUniqueIndex()
    {
        var token = Guid.NewGuid().ToString("N");
        var lower = $"casecheck_{token}@example.com";
        var upper = $"CASECHECK_{token}@EXAMPLE.COM";

        async Task<bool> TryRegisterAsync(string email)
        {
            try
            {
                await SendAsync(new RegisterCommand(email, "SecurePass123!", "Test Student", null, UserRole.Student));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            TryRegisterAsync(lower),
            TryRegisterAsync(upper),
            TryRegisterAsync($"  CaseCheck_{token}@Example.Com  "));

        outcomes.Count(ok => ok).Should().Be(1);
        outcomes.Count(ok => !ok).Should().Be(2);

        var savedUser = await Db.Users.AsNoTracking()
            .SingleAsync(u => u.Email.ToLower() == lower);
        savedUser.Email.Should().Be(lower);

        // Verify PostgreSQL functional index UX_Users_NormalizedEmail rejects direct DB bypass
        Db.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = upper,
            PasswordHash = "$2a$12$hash",
            FullName = "Duplicate",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        pg.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pg.ConstraintName.Should().Be(DbUpdateExceptionExtensions.UsersNormalizedEmailIndex);
    }
}

public class ForgotPasswordEmailValidationTests : IntegrationTestBase
{
    public ForgotPasswordEmailValidationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("owner@example")]
    [InlineData("owner@example..com")]
    public async Task InvalidEmail_ReturnsBadRequestInsteadOfContinuingToOtp(string email)
    {
        using var client = Factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task UnknownEmail_ReturnsUniformSuccessWithoutRevealingRegistrationState()
    {
        using var client = Factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = $"unregistered-{Guid.NewGuid():N}@example.com" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Contains("Nếu email này đã được đăng ký", body.GetProperty("message").GetString());
    }
}

public class PasswordResetAtomicityTests : IntegrationTestBase
{
    private static IOptions<PasswordResetOptions> TestOptions() =>
        Options.Create(new PasswordResetOptions
        {
            HmacSecret = "test-dedicated-password-reset-hmac-secret-at-least-32-chars!"
        });

    public PasswordResetAtomicityTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task ResetToken_IsStoredAsHmacDigest_AndConcurrentConsumptionHasExactlyOneWinner()
    {
        var redis = Factory.Services.GetRequiredService<IConnectionMultiplexer>();
        var store = new PasswordResetOtpStore(TestOptions(), redis);
        var email = $"audit-{Guid.NewGuid():N}@test.local";
        const string rawToken = "single-use-secret-token-value";

        await store.SetResetTokenAsync(email, rawToken, TimeSpan.FromMinutes(1));

        // Plaintext reset token must never be stored in Redis
        var storedRaw = (string?)await redis.GetDatabase().StringGetAsync($"tutorhub:auth:token:reset-password:{email}");
        Assert.NotNull(storedRaw);
        Assert.DoesNotContain(rawToken, storedRaw);
        Assert.Equal(64, storedRaw.Length);

        Assert.False(await store.ValidateAndConsumeResetTokenAsync(email, "wrong"));
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => store.ValidateAndConsumeResetTokenAsync(email, rawToken)));
        Assert.Equal(1, outcomes.Count(x => x));
    }

    [Fact]
    public async Task Otp_IsStoredAsHmacDigest_ConcurrentAttemptsEnforceLimit_AndValidCodeIsSingleUse()
    {
        var redis = Factory.Services.GetRequiredService<IConnectionMultiplexer>();
        var store = new PasswordResetOtpStore(TestOptions(), redis);
        var email = $"audit-{Guid.NewGuid():N}@test.local";
        const string rawOtp = "123456";

        await store.SetOtpAsync(email, rawOtp, TimeSpan.FromMinutes(1));

        // Plaintext OTP must never be stored in Redis
        var key = $"tutorhub:auth:otp:forgot-password:{email}";
        var storedJson = (string?)await redis.GetDatabase().StringGetAsync(key);
        Assert.NotNull(storedJson);
        Assert.DoesNotContain(rawOtp, storedJson);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => store.VerifyAndConsumeOtpAsync(email, "000000")));
        Assert.Equal(4, outcomes.Count(x => x == OtpVerificationStatus.InvalidOtp));
        Assert.Equal(1, outcomes.Count(x => x == OtpVerificationStatus.MaxAttemptsExceeded));
        Assert.Equal(OtpVerificationStatus.ExpiredOrNotFound, await store.VerifyAndConsumeOtpAsync(email, rawOtp));

        await store.SetOtpAsync(email, rawOtp, TimeSpan.FromMinutes(1));
        var ttlBefore = await redis.GetDatabase().KeyTimeToLiveAsync(key);
        Assert.Equal(OtpVerificationStatus.InvalidOtp, await store.VerifyAndConsumeOtpAsync(email, "000000"));
        var ttlAfter = await redis.GetDatabase().KeyTimeToLiveAsync(key);
        Assert.True(ttlAfter.HasValue && ttlAfter > TimeSpan.Zero && ttlAfter <= ttlBefore);

        var successes = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => store.VerifyAndConsumeOtpAsync(email, rawOtp)));
        Assert.Equal(1, successes.Count(x => x == OtpVerificationStatus.Success));
    }

    [Fact]
    public async Task OtpCooldown_IsAtomicAcrossConcurrentRequests_AndEnforcesHourlyCap()
    {
        var redis = Factory.Services.GetRequiredService<IConnectionMultiplexer>();
        var store = new PasswordResetOtpStore(TestOptions(), redis);
        var email = $"cooldown-{Guid.NewGuid():N}@test.local";

        // 10 concurrent requests within cooldown window -> exactly 1 acquires
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => store.TryAcquireOtpCooldownAsync(email, TimeSpan.FromSeconds(60), maxRequestsPerHour: 5)));
        Assert.Equal(1, concurrent.Count(allowed => allowed));

        // Different email with 1s cooldown and max 2/hour verifies hourly cap
        var capEmail = $"hourly-{Guid.NewGuid():N}@test.local";
        Assert.True(await store.TryAcquireOtpCooldownAsync(capEmail, TimeSpan.FromSeconds(1), maxRequestsPerHour: 2));
        Assert.False(await store.TryAcquireOtpCooldownAsync(capEmail, TimeSpan.FromSeconds(1), maxRequestsPerHour: 2));
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        Assert.True(await store.TryAcquireOtpCooldownAsync(capEmail, TimeSpan.FromSeconds(1), maxRequestsPerHour: 2));
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        Assert.False(await store.TryAcquireOtpCooldownAsync(capEmail, TimeSpan.FromSeconds(1), maxRequestsPerHour: 2));
    }
}

public class StatelessAccessTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task BanDoesNotInvalidateIssuedHttpTokenForReadsOrWrites()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var hasher = Scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var currentPassword = Guid.NewGuid().ToString();
        var newPassword = Guid.NewGuid().ToString();
        user.PasswordHash = hasher.HashPassword(currentPassword);
        await Db.SaveChangesAsync();
        SetCurrentUser(user.Id, user.Role);
        using var client = Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/wallets/me")).StatusCode);
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wallets/me")).StatusCode);
        user.Ban();
        await Db.SaveChangesAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/notifications/unread-count")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wallets/me")).StatusCode);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword, newPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Db.Entry(user).ReloadAsync();
        Assert.True(hasher.VerifyPassword(newPassword, user.PasswordHash));
        Assert.Equal(TutorHub.Domain.Enums.AccountStatus.Banned, user.Status);
    }
}
