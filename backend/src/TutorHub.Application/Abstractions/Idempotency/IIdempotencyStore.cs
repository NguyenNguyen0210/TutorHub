namespace TutorHub.Application.Abstractions.Idempotency;

public enum IdempotencyStatus
{
    Acquired,          // Lock acquired, execution allowed to continue
    InFlight,          // Previous concurrent request is still running -> 409 Conflict
    CachedAvailable,   // Previous request completed successfully -> 200 Replay
    PayloadMismatch,   // Key reused with different payload/hash -> 422 Unprocessable
    Failed             // Previous request with this key failed -> 409 Conflict (verify outcome before retrying with a new key)
}

public record IdempotencyAcquireResult(
    IdempotencyStatus Status,
    int? CachedStatusCode = null,
    string? CachedContentType = null,
    string? CachedResponseBody = null,
    string? ErrorMessage = null);

public interface IIdempotencyStore
{
    /// <summary>
    /// Attempts to acquire an execution lock for the given idempotency key.
    /// Returns Acquired if this is a fresh key, InFlight if already running,
    /// CachedAvailable if already completed, Failed if a previous attempt failed,
    /// or PayloadMismatch if body/query/endpoint hash differed.
    /// </summary>
    Task<IdempotencyAcquireResult> TryAcquireAsync(
        string key,
        Guid? userId,
        string endpoint,
        string requestHash,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a Processing record as Completed and stores the response status, content type, and body.
    /// </summary>
    Task SaveCompletedAsync(
        string key,
        Guid? userId,
        int statusCode,
        string contentType,
        string responseBody,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a Processing record as Failed in case of downstream exception.
    /// </summary>
    Task ReleaseFailedAsync(
        string key,
        Guid? userId,
        CancellationToken cancellationToken = default);
}
