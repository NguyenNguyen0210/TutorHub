using System.Net;
using Amazon.S3;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Storage;

namespace TutorHub.Infrastructure.Storage.CloudflareR2;

/// <summary>
/// Stores private chat attachments in Cloudflare R2 under <c>conversations/attachments/</c>
/// while preserving the flat <c>{guid}{ext}</c> storage key expected by
/// <c>GET /api/v1/conversations/{id}/messages/attachments/{storageKey}</c>.
/// Falls back read-only to legacy local disk files (<c>uploads/attachments/</c>) so
/// pre-migration attachments remain accessible without data loss.
/// </summary>
public sealed class R2FileStorage : IFileStorage
{
    private const string KeyPrefix = "conversations/attachments/";

    private readonly IObjectStorageService _objectStorage;
    private readonly string _legacyDirectory;
    private readonly ILogger<R2FileStorage> _logger;

    public R2FileStorage(
        IObjectStorageService objectStorage,
        IHostEnvironment environment,
        ILogger<R2FileStorage> logger)
    {
        _objectStorage = objectStorage;
        _legacyDirectory = Path.Combine(environment.ContentRootPath, "uploads", "attachments");
        _logger = logger;
    }

    public async Task<string> SaveAsync(
        Stream fileStream,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var extension = contentType switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            _ => Path.GetExtension(fileName).ToLowerInvariant()
        };

        if (string.IsNullOrWhiteSpace(extension) || extension.Contains('/') || extension.Contains('\\'))
        {
            extension = ".bin";
        }

        if (fileStream.CanSeek)
        {
            fileStream.Position = 0;
        }

        var storageKey = $"{Guid.NewGuid():N}{extension}";
        await _objectStorage.UploadAsync(fileStream, ToObjectKey(storageKey), contentType, cancellationToken);
        return storageKey;
    }

    public async Task<Stream?> GetAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var sanitizedKey = Path.GetFileName(storageKey);
        if (string.IsNullOrWhiteSpace(sanitizedKey))
        {
            return null;
        }

        try
        {
            return await _objectStorage.DownloadAsync(ToObjectKey(sanitizedKey), cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return TryOpenLegacyLocalFile(sanitizedKey);
        }
        catch (FileNotFoundException)
        {
            return TryOpenLegacyLocalFile(sanitizedKey);
        }
    }

    public async Task DeleteAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var sanitizedKey = Path.GetFileName(storageKey);
        if (string.IsNullOrWhiteSpace(sanitizedKey))
        {
            return;
        }

        await _objectStorage.DeleteAsync(ToObjectKey(sanitizedKey), cancellationToken);
    }

    internal static string ToObjectKey(string storageKey) => KeyPrefix + Path.GetFileName(storageKey);

    private Stream? TryOpenLegacyLocalFile(string sanitizedKey)
    {
        var legacyPath = Path.Combine(_legacyDirectory, sanitizedKey);
        if (!File.Exists(legacyPath))
        {
            return null;
        }

        _logger.LogInformation("Serving legacy local chat attachment fallback for StorageKey={StorageKey}", sanitizedKey);
        return new FileStream(legacyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }
}
