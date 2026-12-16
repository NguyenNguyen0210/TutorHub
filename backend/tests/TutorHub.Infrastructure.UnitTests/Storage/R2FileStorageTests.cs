using System.Net;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using FluentAssertions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Storage.CloudflareR2;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.Storage;

public class R2FileStorageTests
{
    [Fact]
    public async Task SaveAndGet_UsesR2PrefixWithFlatStorageKey()
    {
        var saved = new Dictionary<string, byte[]>();
        var objectStorage = new Mock<IObjectStorageService>();
        objectStorage.Setup(s => s.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream stream, string key, string ct, CancellationToken _) =>
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                saved[key] = ms.ToArray();
                return new StoredFileResult(key, ms.Length, ct, "\"etag\"");
            });
        objectStorage.Setup(s => s.DownloadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, CancellationToken _) =>
                saved.TryGetValue(key, out var bytes)
                    ? (Stream)new MemoryStream(bytes)
                    : throw new FileNotFoundException("Not found", key));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"tutorhub-r2-test-{Guid.NewGuid():N}");
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.ContentRootPath).Returns(tempRoot);

        var fileStorage = new R2FileStorage(objectStorage.Object, env.Object, NullLogger<R2FileStorage>.Instance);
        var payload = Encoding.UTF8.GetBytes("hello chat attachment");

        using var uploadStream = new MemoryStream(payload);
        var storageKey = await fileStorage.SaveAsync(uploadStream, "notes.txt", "text/plain");

        storageKey.Should().NotContain("/");
        storageKey.Should().EndWith(".txt");
        saved.Should().ContainKey($"conversations/attachments/{storageKey}");

        await using var downloaded = await fileStorage.GetAsync(storageKey);
        downloaded.Should().NotBeNull();
        using var reader = new StreamReader(downloaded!);
        (await reader.ReadToEndAsync()).Should().Be("hello chat attachment");
    }

    [Fact]
    public async Task GetAsync_WhenNotInR2_FallsBackReadOnlyToLegacyLocalAttachment()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tutorhub-legacy-test-{Guid.NewGuid():N}");
        var legacyDir = Path.Combine(tempRoot, "uploads", "attachments");
        Directory.CreateDirectory(legacyDir);
        var legacyKey = $"{Guid.NewGuid():N}.txt";
        var legacyFile = Path.Combine(legacyDir, legacyKey);
        await File.WriteAllTextAsync(legacyFile, "legacy attachment content");

        try
        {
            var objectStorage = new Mock<IObjectStorageService>();
            objectStorage.Setup(s => s.DownloadAsync($"conversations/attachments/{legacyKey}", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new AmazonS3Exception("Not Found") { StatusCode = HttpStatusCode.NotFound });

            var env = new Mock<IHostEnvironment>();
            env.SetupGet(e => e.ContentRootPath).Returns(tempRoot);

            var fileStorage = new R2FileStorage(objectStorage.Object, env.Object, NullLogger<R2FileStorage>.Instance);
            await using var stream = await fileStorage.GetAsync(legacyKey);
            stream.Should().NotBeNull();
            using var reader = new StreamReader(stream!);
            (await reader.ReadToEndAsync()).Should().Be("legacy attachment content");
            File.Exists(legacyFile).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadRangeAndCopyObject_UseAwsSdkByteRangeAndETagToMatch()
    {
        var s3 = new Mock<IAmazonS3>();
        GetObjectRequest? capturedGet = null;
        s3.Setup(c => c.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GetObjectRequest, CancellationToken>((req, _) => capturedGet = req)
            .ReturnsAsync(new GetObjectResponse { ResponseStream = new MemoryStream([1, 2, 3, 4]) });

        CopyObjectRequest? capturedCopy = null;
        s3.Setup(c => c.CopyObjectAsync(It.IsAny<CopyObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CopyObjectRequest, CancellationToken>((req, _) => capturedCopy = req)
            .ThrowsAsync(new AmazonS3Exception("Precondition Failed") { StatusCode = HttpStatusCode.PreconditionFailed });

        var service = new CloudflareR2ObjectStorageService(
            s3.Object,
            Options.Create(new CloudflareR2Options { BucketName = "test-bucket" }),
            NullLogger<CloudflareR2ObjectStorageService>.Instance);

        await using var rangeStream = await service.DownloadRangeAsync("staging/demo.mp4", 0, 4095);
        capturedGet.Should().NotBeNull();
        capturedGet!.ByteRange.Start.Should().Be(0);
        capturedGet.ByteRange.End.Should().Be(4095);
        rangeStream.Length.Should().Be(4);

        var act = () => service.CopyObjectAsync("staging/demo.mp4", "tutors/demo.mp4", expectedSourceETag: "\"v1\"");
        await act.Should().ThrowAsync<ConflictException>();
        capturedCopy.Should().NotBeNull();
        capturedCopy!.ETagToMatch.Should().Be("\"v1\"");
        capturedCopy.SourceKey.Should().Be("staging/demo.mp4");
        capturedCopy.DestinationKey.Should().Be("tutors/demo.mp4");
    }
}
