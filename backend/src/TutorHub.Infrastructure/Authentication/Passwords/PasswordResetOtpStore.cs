using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Authentication.Passwords;

public class PasswordResetOtpStore : IPasswordResetOtpStore
{
    private const int MaxAllowedAttempts = 5;

    // Atomically enforce per-account cooldown + hourly cap in a single Redis round-trip.
    // KEYS[1] = cooldown key, KEYS[2] = hourly counter key
    // ARGV[1] = cooldownMs, ARGV[2] = maxRequestsPerHour
    private const string AcquireCooldownScript = """
        if redis.call('EXISTS', KEYS[1]) == 1 then
            return 0
        end
        local current = tonumber(redis.call('GET', KEYS[2]) or '0')
        if current >= tonumber(ARGV[2]) then
            return 0
        end
        redis.call('SET', KEYS[1], '1', 'PX', tonumber(ARGV[1]))
        local next = redis.call('INCR', KEYS[2])
        if next == 1 then
            redis.call('EXPIRE', KEYS[2], 3600)
        end
        return 1
        """;

    // Check HMAC digest, consume on match, and count failed attempts in one atomic Redis call
    // while preserving the remaining TTL on failed attempts.
    private const string VerifyOtpScript = """
        local value = redis.call('GET', KEYS[1])
        if not value then return 2 end
        local ok, record = pcall(cjson.decode, value)
        if not ok or type(record) ~= 'table' or type(record.Otp) ~= 'string' then
            redis.call('DEL', KEYS[1])
            return 2
        end
        local ttl = redis.call('PTTL', KEYS[1])
        if ttl <= 0 then
            redis.call('DEL', KEYS[1])
            return 2
        end
        if record.Otp == ARGV[1] then
            redis.call('DEL', KEYS[1])
            return 0
        end
        record.Attempts = (tonumber(record.Attempts) or 0) + 1
        if record.Attempts >= tonumber(ARGV[2]) then
            redis.call('DEL', KEYS[1])
            return 3
        end
        redis.call('SET', KEYS[1], cjson.encode(record), 'PX', ttl)
        return 1
        """;

    private const string ConsumeResetTokenScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
            return redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private readonly IDatabase? _database;
    private readonly byte[] _hmacKey;
    private readonly string _keyPrefix;

    private sealed class OtpRecord
    {
        public string Otp { get; set; } = default!;
        public int Attempts { get; set; }
    }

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

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private string BuildKey(string key) => $"{_keyPrefix}{key}";

    private string GetOtpKey(string normalizedEmail) =>
        BuildKey($"auth:otp:forgot-password:{normalizedEmail}");

    private string GetCooldownKey(string normalizedEmail) =>
        BuildKey($"auth:otp:cooldown:{normalizedEmail}");

    private string GetHourlyCountKey(string normalizedEmail) =>
        BuildKey($"auth:otp:hourly:{normalizedEmail}");

    private string GetResetTokenKey(string normalizedEmail) =>
        BuildKey($"auth:token:reset-password:{normalizedEmail}");

    private string ComputeDigest(string purpose, string normalizedEmail, string rawValue)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        var input = Encoding.UTF8.GetBytes($"{purpose}:{normalizedEmail}:{rawValue}");
        return Convert.ToHexString(hmac.ComputeHash(input)).ToLowerInvariant();
    }

    public async Task<bool> TryAcquireOtpCooldownAsync(
        string email,
        TimeSpan cooldown,
        int maxRequestsPerHour,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database == null) return true;

        var normalized = NormalizeEmail(email);
        var cooldownMs = Math.Max(1000L, (long)cooldown.TotalMilliseconds);
        var result = await _database.ScriptEvaluateAsync(
            AcquireCooldownScript,
            new RedisKey[] { GetCooldownKey(normalized), GetHourlyCountKey(normalized) },
            new RedisValue[] { cooldownMs, maxRequestsPerHour });

        return (int)result == 1;
    }

    public async Task SetOtpAsync(string email, string otp, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database == null) return;

        var normalized = NormalizeEmail(email);
        var digest = ComputeDigest("otp", normalized, otp.Trim());
        var record = new OtpRecord { Otp = digest, Attempts = 0 };
        await _database.StringSetAsync(GetOtpKey(normalized), JsonSerializer.Serialize(record), expiry);
    }

    public async Task<OtpVerificationStatus> VerifyAndConsumeOtpAsync(string email, string otp, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database == null) return OtpVerificationStatus.ExpiredOrNotFound;

        var normalized = NormalizeEmail(email);
        var digest = ComputeDigest("otp", normalized, otp.Trim());
        var result = await _database.ScriptEvaluateAsync(
            VerifyOtpScript,
            new RedisKey[] { GetOtpKey(normalized) },
            new RedisValue[] { digest, MaxAllowedAttempts });

        return (OtpVerificationStatus)(int)result;
    }

    public async Task SetResetTokenAsync(string email, string resetToken, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database == null) return;

        var normalized = NormalizeEmail(email);
        var digest = ComputeDigest("reset-token", normalized, resetToken.Trim());
        await _database.StringSetAsync(GetResetTokenKey(normalized), digest, expiry);
    }

    public async Task<bool> ValidateAndConsumeResetTokenAsync(string email, string resetToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_database == null) return false;

        var normalized = NormalizeEmail(email);
        var digest = ComputeDigest("reset-token", normalized, resetToken.Trim());
        var result = await _database.ScriptEvaluateAsync(
            ConsumeResetTokenScript,
            new RedisKey[] { GetResetTokenKey(normalized) },
            new RedisValue[] { digest });

        return (int)result == 1;
    }
}
