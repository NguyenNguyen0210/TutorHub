using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Infrastructure.Authentication.Passwords;

namespace TutorHub.Api.IntegrationTests;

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
