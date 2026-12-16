using TutorHub.Domain.Enums;

namespace TutorHub.Application.Abstractions.Storage;

public interface IObjectStorageService
{
    /// <summary>
    /// Business-visible origin of objects written through this implementation.
    /// Implementations report their configured provider; callers must not assume one.
    /// </summary>
    StorageProvider Provider { get; }
    Task<StoredFileResult> UploadAsync(
        Stream stream,
        string objectKey,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<Stream> DownloadAsync(
        string objectKey,
        CancellationToken cancellationToken = default);

    Task<Stream> DownloadRangeAsync(
        string objectKey,
        long from,
        long to,
        CancellationToken cancellationToken = default);

    Task<StoredFileResult> CopyObjectAsync(
        string sourceKey,
        string destinationKey,
        string? expectedSourceETag = null,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string objectKey,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        string objectKey,
        CancellationToken cancellationToken = default);

    Task<StoredFileResult?> GetMetadataAsync(
        string objectKey,
        CancellationToken cancellationToken = default);

    Task<string> GenerateDownloadUrlAsync(
        string objectKey,
        TimeSpan expiration,
        CancellationToken cancellationToken = default);

    Task<string> GenerateUploadUrlAsync(
        string objectKey,
        string contentType,
        long contentLength,
        TimeSpan expiration,
        CancellationToken cancellationToken = default);
}
