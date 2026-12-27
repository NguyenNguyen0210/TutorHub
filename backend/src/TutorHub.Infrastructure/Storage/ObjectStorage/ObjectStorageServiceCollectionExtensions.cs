using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Files;

namespace TutorHub.Infrastructure.Storage.ObjectStorage;

internal static class ObjectStorageServiceCollectionExtensions
{
    internal static void AddObjectStorage(this IServiceCollection services)
    {
        services.AddOptions<ObjectStorageOptions>()
            .BindConfiguration(ObjectStorageOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<MediaUrlOptions>()
            .BindConfiguration(MediaUrlOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IAmazonS3>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;
            var region = options.Region.Trim();

            var config = string.IsNullOrWhiteSpace(options.ServiceUrl)
                ? new AmazonS3Config
                {
                    RegionEndpoint = RegionEndpoint.GetBySystemName(region)
                }
                : new AmazonS3Config
                {
                    ServiceURL = options.ServiceUrl.Trim(),
                    ForcePathStyle = true,
                    AuthenticationRegion = region
                };

            if (!string.IsNullOrWhiteSpace(options.AccessKeyId) &&
                !string.IsNullOrWhiteSpace(options.SecretAccessKey))
            {
                var credentials = new BasicAWSCredentials(
                    options.AccessKeyId.Trim(),
                    options.SecretAccessKey.Trim());
                return new AmazonS3Client(credentials, config);
            }

            // Use the AWS default credentials chain (IAM Role on EC2/ECS/EKS or ~/.aws/credentials).
            return new AmazonS3Client(config);
        });

        services.AddScoped<IObjectStorageService, ObjectStorageService>();
    }
}
