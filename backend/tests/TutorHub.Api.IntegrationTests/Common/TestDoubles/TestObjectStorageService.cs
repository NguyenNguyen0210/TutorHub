using System.Collections.Concurrent;
using System.Security.Cryptography;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

internal sealed class TestObjectStorageService : IObjectStorageService
{
    private readonly ConcurrentDictionary<string, (byte[] Content, string ContentType, string ETag)> _objects = new();
    private int _existsCallCount;
    public int ObjectCount => _objects.Count;
    public int ExistsCallCount => Volatile.Read(ref _existsCallCount);
    public bool FailNextUploadAfterWrite { get; set; }
    public Func<string, Task>? OnBeforeUploadReturnAsync { get; set; }

    public StorageProvider Provider => StorageProvider.LocalFileSystem;

    public async Task<StoredFileResult> UploadAsync(
        Stream stream, string objectKey, string contentType, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        var content = buffer.ToArray();
        var etag = ComputeETag(content);
        _objects[objectKey] = (content, contentType, etag);
        var hook = OnBeforeUploadReturnAsync;
        if (hook != null)
        {
            OnBeforeUploadReturnAsync = null;
            await hook(objectKey);
        }
        if (FailNextUploadAfterWrite) { FailNextUploadAfterWrite = false; throw new IOException("Simulated storage failure after write."); }
        return new StoredFileResult(objectKey, content.LongLength, contentType, etag);
    }

    public Task<Stream> DownloadAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        if (!_objects.TryGetValue(objectKey, out var value))
            throw new FileNotFoundException("Test object not found.", objectKey);
        return Task.FromResult<Stream>(new MemoryStream(value.Content, writable: false));
    }

    public Task<Stream> DownloadRangeAsync(string objectKey, long from, long to, CancellationToken cancellationToken = default)
    {
        if (!_objects.TryGetValue(objectKey, out var value))
            throw new FileNotFoundException("Test object not found.", objectKey);
        if (value.Content.Length == 0 || from >= value.Content.Length)
            return Task.FromResult<Stream>(new MemoryStream([], writable: false));

        var start = (int)Math.Max(0, from);
        var end = (int)Math.Min(value.Content.Length - 1, to);
        var length = Math.Max(0, end - start + 1);
        var slice = new byte[length];
        Buffer.BlockCopy(value.Content, start, slice, 0, length);
        return Task.FromResult<Stream>(new MemoryStream(slice, writable: false));
    }

    public Task<StoredFileResult> CopyObjectAsync(
        string sourceKey,
        string destinationKey,
        string? expectedSourceETag = null,
        CancellationToken cancellationToken = default)
    {
        if (!_objects.TryGetValue(sourceKey, out var value))
            throw new NotFoundException("Uploaded file was no longer found in staging storage.");

        if (!string.IsNullOrEmpty(expectedSourceETag) &&
            !string.Equals(value.ETag, expectedSourceETag, StringComparison.Ordinal))
        {
            throw new ConflictException("Uploaded file changed during verification. Please upload the file again.");
        }

        _objects[destinationKey] = value;
        return Task.FromResult(new StoredFileResult(destinationKey, value.Content.LongLength, value.ContentType, value.ETag));
    }

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        _objects.TryRemove(objectKey, out _);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _existsCallCount);
        return Task.FromResult(_objects.ContainsKey(objectKey));
    }

    public Task<StoredFileResult?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        if (!_objects.TryGetValue(objectKey, out var value))
            return Task.FromResult<StoredFileResult?>(null);
        return Task.FromResult<StoredFileResult?>(
            new StoredFileResult(objectKey, value.Content.LongLength, value.ContentType, value.ETag));
    }

    public Task<string> GenerateDownloadUrlAsync(
        string objectKey, TimeSpan expiration, CancellationToken cancellationToken = default)
        => Task.FromResult($"https://storage.test/{objectKey}");

    public Task<string> GenerateUploadUrlAsync(
        string objectKey, string contentType, long contentLength, TimeSpan expiration, CancellationToken cancellationToken = default)
        => Task.FromResult($"https://storage.test/upload/{objectKey}");

    private static string ComputeETag(byte[] content)
        => $"\"{Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()}\"";
}
