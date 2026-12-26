using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Authentication.Passwords;

public class PasswordResetOtpStore : IPasswordResetOtpStore
{
    private const int MaxAllowedAttempts = 5;
    private static readonly TimeSpan AttemptsWindow = TimeSpan.FromMinutes(15);

    private readonly IDatabase? _database;
    private readonly byte[] _hmacKey;
    private readonly string _keyPrefix;

    public PasswordResetOtpStore(
        IOptions<PasswordResetOptions> options,
        IConnectionMultiplexer? multiplexer = null,
        IOptions<RedisOptions>? redisOptions = null)
    {
        var secret = options.Value.HmacSecret;
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
        {
            throw new ArgumentException("PasswordReset:HmacSecret must be at least 32 characters long.", nameof(options));
        }

        _hmacKey = Encoding.UTF8.GetBytes(secret);
        _database = multiplexer?.GetDatabase();
        _keyPrefix = redisOptions?.Value.NormalizedInstancePrefix ?? "tutorhub:";
    }

    private string Key(string kind, string email) =>
        $"{_keyPrefix}auth:{kind}:{email.Trim().ToLowerInvariant()}";

    private string Hash(string purpose, string email, string rawValue)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        var input = Encoding.UTF8.GetBytes($"{purpose}:{email.Trim().ToLowerInvariant()}:{rawValue.Trim()}");
        return Convert.ToHexString(hmac.ComputeHash(input)).ToLowerInvariant();
    }

    public async Task<bool> TryAcquireOtpCooldownAsync(
        string email,
        TimeSpan cooldown,
        int maxRequestsPerHour,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return true;

        var effectiveCooldown = cooldown < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : cooldown;
        var acquired = await _database.StringSetAsync(
            Key("otp:cooldown", email),
            "1",
            effectiveCooldown,
            When.NotExists);

        if (!acquired) return false;

        var hourlyKey = Key("otp:hourly", email);
        var count = await _database.StringIncrementAsync(hourlyKey);
        if (count == 1)
        {
            await _database.KeyExpireAsync(hourlyKey, TimeSpan.FromHours(1));
        }

        return count <= maxRequestsPerHour;
    }

    public async Task SetOtpAsync(string email, string otp, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return;

        await _database.KeyDeleteAsync(Key("otp:attempts", email));
        await _database.StringSetAsync(Key("otp:forgot-password", email), Hash("otp", email, otp), expiry);
    }

    public async Task<OtpVerificationStatus> VerifyAndConsumeOtpAsync(string email, string otp, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return OtpVerificationStatus.ExpiredOrNotFound;

        var otpKey = Key("otp:forgot-password", email);
        var attemptsKey = Key("otp:attempts", email);
        var stored = await _database.StringGetAsync(otpKey);
        if (!stored.HasValue) return OtpVerificationStatus.ExpiredOrNotFound;

        if (string.Equals((string?)stored, Hash("otp", email, otp), StringComparison.Ordinal))
        {
            if (!await _database.KeyDeleteAsync(otpKey))
                return OtpVerificationStatus.ExpiredOrNotFound;

            await _database.KeyDeleteAsync(attemptsKey);
            return OtpVerificationStatus.Success;
        }

        var attempts = await _database.StringIncrementAsync(attemptsKey);
        if (attempts == 1)
        {
            await _database.KeyExpireAsync(attemptsKey, AttemptsWindow);
        }

        if (attempts < MaxAllowedAttempts)
            return OtpVerificationStatus.InvalidOtp;

        if (attempts == MaxAllowedAttempts)
        {
            await _database.KeyDeleteAsync(otpKey);
            return OtpVerificationStatus.MaxAttemptsExceeded;
        }

        return OtpVerificationStatus.ExpiredOrNotFound;
    }

    public async Task SetResetTokenAsync(string email, string resetToken, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return;

        await _database.StringSetAsync(Key("token:reset-password", email), Hash("reset-token", email, resetToken), expiry);
    }

    public async Task<bool> ValidateAndConsumeResetTokenAsync(string email, string resetToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database is null) return false;

        var key = Key("token:reset-password", email);
        var stored = await _database.StringGetAsync(key);
        if (!stored.HasValue || !string.Equals((string?)stored, Hash("reset-token", email, resetToken), StringComparison.Ordinal))
            return false;

        return await _database.KeyDeleteAsync(key);
    }
}
