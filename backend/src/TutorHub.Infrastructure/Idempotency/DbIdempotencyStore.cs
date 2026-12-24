using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Idempotency;

/// <summary>
/// PostgreSQL-backed idempotency store with a strict one-way state machine:
/// Not Exists -> Processing -> Completed | Failed.
/// Never performs automatic takeover of unresolved Processing or Failed records.
/// </summary>
public class DbIdempotencyStore : IIdempotencyStore
{
    public const string KeyUserUniqueConstraintName = "IX_IdempotencyRecords_Key_UserId";

    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ILogger<DbIdempotencyStore> _logger;

    public DbIdempotencyStore(
        IAppDbContext context,
        IClock clock,
        ILogger<DbIdempotencyStore> logger)
    {
        _context = context;
        _clock = clock;
        _logger = logger;
    }

    public async Task<RequestOutcome> GetOutcomeAsync(
        Guid userId, string key, string endpoint, CancellationToken cancellationToken)
    {
        var record = await _context.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(r => r.UserId == userId && r.Key == key && r.Endpoint == endpoint, cancellationToken);

        // No proof for missing keys or for requests made before atomic receipts.
        if (record?.ResultId is not Guid resultId)
            return new("unknown");

        // The business write can be durable even when the filter failed or never finished.
        if (resultId != Guid.Empty)
            return new("applied", resultId, await GetValidRedirectAsync(record, cancellationToken));

        if (record.Status == IdempotencyRecordStatus.Failed ||
            (record.Status == IdempotencyRecordStatus.Completed && record.ResponseStatusCode is >= 400 and < 500))
            return new("notApplied");

        if (record.Status == IdempotencyRecordStatus.Processing)
            return new("processing");

        return new("unknown");
    }

    private async Task<string?> GetValidRedirectAsync(IdempotencyRecord record, CancellationToken cancellationToken)
    {
        if (record.Endpoint is not ("/api/v1/payments/vnpay/create-url" or "/api/v1/wallets/me/top-up/vnpay")
            || record.Status != IdempotencyRecordStatus.Completed || record.HasExpired(_clock.UtcNow)
            || string.IsNullOrEmpty(record.ResponseBody))
            return null;

        // Never expose the cached response (e.g. bank details) through the status endpoint.
        var response = System.Text.Json.JsonSerializer.Deserialize<RedirectResponse>(record.ResponseBody,
            System.Text.Json.JsonSerializerOptions.Web);
        if (response?.Data is not { } data || data.ExpireAt <= _clock.UtcNow)
            return null;

        // An IPN or a wallet payment may already have settled this attempt.
        var pending = record.Endpoint == "/api/v1/wallets/me/top-up/vnpay"
            ? await _context.TopUpRequests.AnyAsync(t => t.Id == record.ResultId
                && t.Wallet.UserId == record.UserId && t.Status == TopUpRequestStatus.Pending, cancellationToken)
            : await _context.Transactions.AnyAsync(t => t.Id == record.ResultId
                && t.Booking.StudentProfile.UserId == record.UserId && t.Status == TransactionStatus.Pending
                && t.Booking.Status == BookingStatus.Holding, cancellationToken);
        return pending ? data.PaymentUrl : null;
    }

    private record RedirectResponse(RedirectData? Data);
    private record RedirectData(string PaymentUrl, DateTime ExpireAt);

    public async Task<IdempotencyAcquireResult> TryAcquireAsync(
        string key,
        Guid? userId,
        string endpoint,
        string requestHash,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        var existing = await _context.IdempotencyRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Key == key && r.UserId == userId, cancellationToken);

        if (existing is not null)
        {
            return Evaluate(existing, requestHash);
        }

        var now = _clock.UtcNow;
        var newRecord = new IdempotencyRecord
        {
            Id = Guid.NewGuid(),
            Key = key,
            ResultId = Guid.Empty,
            UserId = userId,
            Endpoint = endpoint,
            RequestHash = requestHash,
            Status = IdempotencyRecordStatus.Processing,
            CreatedAt = now,
            ExpiresAt = now.Add(ttl)
        };

        _context.IdempotencyRecords.Add(newRecord);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            // Same tracked row and scoped DbContext as the handler. Status is a concurrency
            // token so a late business write cannot commit after a terminal failure.
            _context.CurrentRequest = newRecord;
            return new IdempotencyAcquireResult(IdempotencyStatus.Acquired);
        }
        catch (DbUpdateException ex) when (IsIdempotencyUniqueViolation(ex))
        {
            _logger.LogInformation(
                "Concurrent idempotency acquisition detected for Key={Key}, UserId={UserId}",
                key,
                userId);

            // Detach failed entity from ChangeTracker so the scoped context remains usable.
            _context.IdempotencyRecords.Entry(newRecord).State = EntityState.Detached;

            var concurrentRecord = await _context.IdempotencyRecords
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Key == key && r.UserId == userId, cancellationToken);

            if (concurrentRecord is not null)
            {
                return Evaluate(concurrentRecord, requestHash);
            }

            throw;
        }
    }

    public async Task SaveCompletedAsync(
        string key,
        Guid? userId,
        int statusCode,
        string contentType,
        string responseBody,
        CancellationToken cancellationToken = default)
    {
        // Bypass ChangeTracker so handler state is never re-evaluated here,
        // and require Status == Processing so Completed/Failed records are never overwritten.
        var affected = await _context.IdempotencyRecords
            .Where(r => r.Key == key && r.UserId == userId && r.Status == IdempotencyRecordStatus.Processing)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Status, IdempotencyRecordStatus.Completed)
                .SetProperty(r => r.ResponseStatusCode, statusCode)
                .SetProperty(r => r.ResponseContentType, contentType)
                .SetProperty(r => r.ResponseBody, responseBody), cancellationToken);

        if (affected != 1)
        {
            _logger.LogWarning(
                "SaveCompletedAsync updated {AffectedRows} rows (expected 1) for Key={Key}, UserId={UserId}",
                affected,
                key,
                userId);
        }
    }

    public async Task ReleaseFailedAsync(
        string key,
        Guid? userId,
        CancellationToken cancellationToken = default)
    {
        // Bypass ChangeTracker so dirty/failing handler entities are never committed or re-thrown here.
        var affected = await _context.IdempotencyRecords
            .Where(r => r.Key == key && r.UserId == userId && r.Status == IdempotencyRecordStatus.Processing)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Status, IdempotencyRecordStatus.Failed), cancellationToken);

        if (affected != 1)
        {
            _logger.LogWarning(
                "ReleaseFailedAsync updated {AffectedRows} rows (expected 1) for Key={Key}, UserId={UserId}",
                affected,
                key,
                userId);
        }
    }

    private IdempotencyAcquireResult Evaluate(IdempotencyRecord record, string requestHash)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Idempotency key payload mismatch for Key={Key}, UserId={UserId}",
                record.Key,
                record.UserId);

            return new IdempotencyAcquireResult(
                IdempotencyStatus.PayloadMismatch,
                ErrorMessage: "Idempotency-Key has already been used with a different request payload.");
        }

        if (record.Status == IdempotencyRecordStatus.Completed && record.HasExpired(_clock.UtcNow))
            return new IdempotencyAcquireResult(IdempotencyStatus.Failed);

        return record.Status switch
        {
            IdempotencyRecordStatus.Completed => new IdempotencyAcquireResult(
                IdempotencyStatus.CachedAvailable,
                record.ResponseStatusCode,
                record.ResponseContentType,
                record.ResponseBody),

            IdempotencyRecordStatus.Processing => new IdempotencyAcquireResult(
                IdempotencyStatus.InFlight,
                ErrorMessage: "A request with the same Idempotency-Key is currently in progress. Please retry after it completes."),

            IdempotencyRecordStatus.Failed => new IdempotencyAcquireResult(
                IdempotencyStatus.Failed,
                ErrorMessage: "A previous request with this Idempotency-Key failed. Please verify the operation outcome and use a new Idempotency-Key to retry."),

            _ => throw new InvalidOperationException($"Unsupported IdempotencyRecordStatus '{record.Status}'.")
        };
    }

    private static bool IsIdempotencyUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: KeyUserUniqueConstraintName
        };
}
