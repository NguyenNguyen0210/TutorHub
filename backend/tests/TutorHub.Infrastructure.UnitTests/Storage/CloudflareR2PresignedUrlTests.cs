using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Infrastructure.UnitTests.Storage;

public class CloudflareR2PresignedUrlTests
{
    [Fact]
    public async Task UploadUrl_SignsTheRequiredContentLength()
    {
        using var client = new AmazonS3Client(
            new BasicAWSCredentials("test-key", "test-secret"),
            new AmazonS3Config
            {
                ServiceURL = "https://example.r2.cloudflarestorage.com",
                ForcePathStyle = true,
                AuthenticationRegion = "auto",
                SignatureVersion = "4"
            });
        var storage = new CloudflareR2ObjectStorageService(
            client,
            Microsoft.Extensions.Options.Options.Create(new CloudflareR2Options { BucketName = "test-bucket" }),
            NullLogger<CloudflareR2ObjectStorageService>.Instance);

        var url = await storage.GenerateUploadUrlAsync(
            "general/user/image.png", "image/png", 12345, TimeSpan.FromMinutes(15));

        Uri.UnescapeDataString(url).Should().Contain("content-length");
    }

    [Fact]
    public async Task DownloadAsync_WhenS3ReturnsNoSuchKey_ThrowsFileNotFoundException()
    {
        var s3Mock = new Mock<IAmazonS3>();
        s3Mock.Setup(x => x.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("The specified key does not exist.")
            {
                ErrorCode = "NoSuchKey",
                StatusCode = HttpStatusCode.NotFound
            });

        var storage = new CloudflareR2ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new CloudflareR2Options { BucketName = "test-bucket" }),
            NullLogger<CloudflareR2ObjectStorageService>.Instance);

        var act = () => storage.DownloadAsync("reports/evidence/missing.png");

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task DownloadRangeAsync_WhenS3ReturnsNotFound_ThrowsFileNotFoundException()
    {
        var s3Mock = new Mock<IAmazonS3>();
        s3Mock.Setup(x => x.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("Not Found")
            {
                StatusCode = HttpStatusCode.NotFound
            });

        var storage = new CloudflareR2ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new CloudflareR2Options { BucketName = "test-bucket" }),
            NullLogger<CloudflareR2ObjectStorageService>.Instance);

        var act = () => storage.DownloadRangeAsync("reports/evidence/missing.png", 0, 4095);

        await act.Should().ThrowAsync<FileNotFoundException>();
    }
}
