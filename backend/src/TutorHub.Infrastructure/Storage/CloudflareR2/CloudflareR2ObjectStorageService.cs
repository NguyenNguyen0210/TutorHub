using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Storage.CloudflareR2;

public sealed class CloudflareR2ObjectStorageService : IObjectStorageService
{
    private readonly IAmazonS3 _s3Client;
    private readonly CloudflareR2Options _options;
    private readonly ILogger<CloudflareR2ObjectStorageService> _logger;

    public CloudflareR2ObjectStorageService(
        IAmazonS3 s3Client,
        IOptions<CloudflareR2Options> options,
        ILogger<CloudflareR2ObjectStorageService> logger)
    {
        _s3Client = s3Client;
        _options = options.Value;
        _logger = logger;
    }

    public StorageProvider Provider => StorageProvider.CloudflareR2;

    public async Task<StoredFileResult> UploadAsync(
        Stream stream,
        string objectKey,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var putRequest = new PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            InputStream = stream,
            ContentType = contentType,
            AutoCloseStream = false,
            DisablePayloadSigning = true // Recommended for Cloudflare R2
        };

        var response = await _s3Client.PutObjectAsync(putRequest, cancellationToken);

        _logger.LogInformation("File uploaded to Cloudflare R2: Bucket={Bucket}, Key={Key}, ETag={ETag}",
            _options.BucketName, objectKey, response.ETag);

        return new StoredFileResult(
            ObjectKey: objectKey,
            Size: stream.CanSeek ? stream.Length : 0,
            ContentType: contentType,
            ETag: response.ETag
        );
    }

    public async Task<Stream> DownloadAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        var getRequest = new GetObjectRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey
        };

        try
        {
            var response = await _s3Client.GetObjectAsync(getRequest, cancellationToken);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound
            || string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException($"Object '{objectKey}' was not found in Cloudflare R2.", ex);
        }
    }

    public async Task<Stream> DownloadRangeAsync(
        string objectKey,
        long from,
        long to,
        CancellationToken cancellationToken = default)
    {
        var getRequest = new GetObjectRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            ByteRange = new ByteRange(from, to)
        };

        try
        {
            using var response = await _s3Client.GetObjectAsync(getRequest, cancellationToken);
            var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            return buffer;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound
            || string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException($"Object '{objectKey}' was not found in Cloudflare R2.", ex);
        }
    }

    public async Task<StoredFileResult> CopyObjectAsync(
        string sourceKey,
        string destinationKey,
        string? expectedSourceETag = null,
        CancellationToken cancellationToken = default)
    {
        var copyRequest = new CopyObjectRequest
        {
            SourceBucket = _options.BucketName,
            SourceKey = sourceKey,
            DestinationBucket = _options.BucketName,
            DestinationKey = destinationKey,
            ETagToMatch = expectedSourceETag
        };

        try
        {
            var response = await _s3Client.CopyObjectAsync(copyRequest, cancellationToken);
            _logger.LogInformation(
                "Copied object in Cloudflare R2: Bucket={Bucket}, SourceKey={SourceKey}, DestinationKey={DestinationKey}, ETag={ETag}",
                _options.BucketName, sourceKey, destinationKey, response.ETag);

            return new StoredFileResult(
                ObjectKey: destinationKey,
                Size: 0,
                ContentType: string.Empty,
                ETag: response.ETag);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new ConflictException("Uploaded file changed during verification. Please upload the file again.");
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NotFoundException("Uploaded file was no longer found in staging storage.");
        }
    }

    public async Task DeleteAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        var deleteRequest = new DeleteObjectRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey
        };

        await _s3Client.DeleteObjectAsync(deleteRequest, cancellationToken);
        _logger.LogInformation("File deleted from Cloudflare R2: Bucket={Bucket}, Key={Key}", _options.BucketName, objectKey);
    }

    public async Task<bool> ExistsAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
        => await GetMetadataAsync(objectKey, cancellationToken) != null;

    public async Task<StoredFileResult?> GetMetadataAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var metaRequest = new GetObjectMetadataRequest
            {
                BucketName = _options.BucketName,
                Key = objectKey
            };

            var response = await _s3Client.GetObjectMetadataAsync(metaRequest, cancellationToken);
            return response.HttpStatusCode == HttpStatusCode.OK
                ? new StoredFileResult(objectKey, response.ContentLength, response.Headers.ContentType, response.ETag)
                : null;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<string> GenerateDownloadUrlAsync(
        string objectKey,
        TimeSpan expiration,
        CancellationToken cancellationToken = default)
    {
        var preSignedUrlRequest = new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(expiration)
        };

        var preSignedUrl = _s3Client.GetPreSignedURL(preSignedUrlRequest);
        return Task.FromResult(preSignedUrl);
    }

    public Task<string> GenerateUploadUrlAsync(
        string objectKey,
        string contentType,
        long contentLength,
        TimeSpan expiration,
        CancellationToken cancellationToken = default)
    {
        var preSignedUrlRequest = new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = DateTime.UtcNow.Add(expiration)
        };
        preSignedUrlRequest.Headers.ContentLength = contentLength;

        var preSignedUrl = _s3Client.GetPreSignedURL(preSignedUrlRequest);
        return Task.FromResult(preSignedUrl);
    }
}
