using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Storage.ObjectStorage;

namespace TutorHub.Infrastructure.UnitTests.Storage;

public class ObjectStorageServiceTests
{
    [Fact]
    public async Task UploadUrl_SignsTheRequiredContentLength_UsingStandardAwsS3VirtualHost()
    {
        using var client = new AmazonS3Client(
            new BasicAWSCredentials("test-key", "test-secret"),
            new AmazonS3Config
            {
                RegionEndpoint = RegionEndpoint.APSoutheast1
            });
        var storage = new ObjectStorageService(
            client,
            Microsoft.Extensions.Options.Options.Create(new ObjectStorageOptions { BucketName = "test-bucket" }),
            NullLogger<ObjectStorageService>.Instance);

        var url = await storage.GenerateUploadUrlAsync(
            "general/user/image.png", "image/png", 12345, TimeSpan.FromMinutes(15));

        url.Should().StartWith("https://test-bucket.s3.ap-southeast-1.amazonaws.com/general/user/image.png");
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

        var storage = new ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new ObjectStorageOptions { BucketName = "test-bucket" }),
            NullLogger<ObjectStorageService>.Instance);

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

        var storage = new ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new ObjectStorageOptions { BucketName = "test-bucket" }),
            NullLogger<ObjectStorageService>.Instance);

        var act = () => storage.DownloadRangeAsync("reports/evidence/missing.png", 0, 4095);

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public void Provider_DefaultsToAwsS3_AndReflectsConfiguredStorageProvider()
    {
        var s3Mock = new Mock<IAmazonS3>();

        var defaultStorage = new ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new ObjectStorageOptions { BucketName = "test-bucket" }),
            NullLogger<ObjectStorageService>.Instance);
        defaultStorage.Provider.Should().Be(StorageProvider.AwsS3);

        var customStorage = new ObjectStorageService(
            s3Mock.Object,
            Microsoft.Extensions.Options.Options.Create(new ObjectStorageOptions
            {
                BucketName = "test-bucket",
                Provider = StorageProvider.MinIO
            }),
            NullLogger<ObjectStorageService>.Instance);
        customStorage.Provider.Should().Be(StorageProvider.MinIO);
    }

    [Fact]
    public void AddObjectStorage_ConfiguresStandardAwsS3ByDefault()
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:BucketName"] = "tutorhub-prod",
            ["ObjectStorage:Region"] = "ap-southeast-1",
            ["ObjectStorage:AccessKeyId"] = "aws-key",
            ["ObjectStorage:SecretAccessKey"] = "aws-secret",
            ["ObjectStorage:PresignedUrlExpirationMinutes"] = "20",
            ["ObjectStorage:VideoUrlExpirationMinutes"] = "90"
        });

        var options = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;
        var urlOptions = provider.GetRequiredService<IOptions<MediaUrlOptions>>().Value;
        var s3Client = provider.GetRequiredService<IAmazonS3>();

        options.ServiceUrl.Should().BeNullOrEmpty();
        options.BucketName.Should().Be("tutorhub-prod");
        options.Region.Should().Be("ap-southeast-1");
        options.Provider.Should().Be(StorageProvider.AwsS3);
        urlOptions.PresignedUrlExpirationMinutes.Should().Be(20);
        urlOptions.VideoUrlExpirationMinutes.Should().Be(90);

        var s3Config = s3Client.Config.Should().BeOfType<AmazonS3Config>().Subject;
        s3Config.RegionEndpoint.Should().Be(RegionEndpoint.APSoutheast1);
        s3Config.ForcePathStyle.Should().BeFalse();
    }

    [Fact]
    public void AddObjectStorage_ConfiguresCustomServiceUrl_WithPathStyle()
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:ServiceUrl"] = "http://localhost:9000",
            ["ObjectStorage:BucketName"] = "tutorhub-minio",
            ["ObjectStorage:AccessKeyId"] = "minio-key",
            ["ObjectStorage:SecretAccessKey"] = "minio-secret",
            ["ObjectStorage:Region"] = "us-east-1",
            ["ObjectStorage:Provider"] = "MinIO"
        });

        var options = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;
        var s3Client = provider.GetRequiredService<IAmazonS3>();

        options.Provider.Should().Be(StorageProvider.MinIO);
        var s3Config = s3Client.Config.Should().BeOfType<AmazonS3Config>().Subject;
        s3Config.ServiceURL.TrimEnd('/').Should().Be("http://localhost:9000");
        s3Config.ForcePathStyle.Should().BeTrue();
        s3Config.AuthenticationRegion.Should().Be("us-east-1");
    }

    [Fact]
    public void AddObjectStorage_AllowsOmittedCredentials_ForAwsIamRole()
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:BucketName"] = "tutorhub-iam-role",
            ["ObjectStorage:Region"] = "ap-southeast-1"
        });

        var options = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;

        options.BucketName.Should().Be("tutorhub-iam-role");
        options.AccessKeyId.Should().BeNullOrEmpty();
        options.SecretAccessKey.Should().BeNullOrEmpty();
        options.Provider.Should().Be(StorageProvider.AwsS3);
    }

    [Theory]
    [InlineData("only-access-key", "")]
    [InlineData("", "only-secret-key")]
    public void AddObjectStorage_RejectsHalfConfiguredCredentials(string accessKey, string secretKey)
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:BucketName"] = "test-bucket",
            ["ObjectStorage:Region"] = "ap-southeast-1",
            ["ObjectStorage:AccessKeyId"] = accessKey,
            ["ObjectStorage:SecretAccessKey"] = secretKey
        });

        Action act = () => _ = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*AccessKeyId*SecretAccessKey*");
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("invalid-region")]
    [InlineData("ap_southeast_1")]
    public void AddObjectStorage_RejectsNonAwsRegion_WhenServiceUrlIsOmitted(string invalidRegion)
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:BucketName"] = "test-bucket",
            ["ObjectStorage:Region"] = invalidRegion,
            ["ObjectStorage:AccessKeyId"] = "test-key",
            ["ObjectStorage:SecretAccessKey"] = "test-secret"
        });

        Action act = () => _ = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*Region*");
    }

    [Theory]
    [InlineData("not-a-valid-url")]
    [InlineData("ftp://storage.example.com")]
    public void AddObjectStorage_RejectsInvalidServiceUrl(string invalidServiceUrl)
    {
        using var provider = BuildServiceProvider(new Dictionary<string, string?>
        {
            ["ObjectStorage:ServiceUrl"] = invalidServiceUrl,
            ["ObjectStorage:BucketName"] = "test-bucket",
            ["ObjectStorage:Region"] = "ap-southeast-1",
            ["ObjectStorage:AccessKeyId"] = "test-key",
            ["ObjectStorage:SecretAccessKey"] = "test-secret"
        });

        Action act = () => _ = provider.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*ServiceUrl*");
    }

    private static ServiceProvider BuildServiceProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddObjectStorage();

        return services.BuildServiceProvider();
    }
}
