using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Storage.ObjectStorage;

public partial class ObjectStorageOptions : IValidatableObject
{
    public const string SectionName = "ObjectStorage";

    /// <summary>
    /// Optional custom S3-compatible endpoint (e.g., MinIO or LocalStack for local development).
    /// Leave empty for standard AWS S3 resolved automatically from <see cref="Region"/>.
    /// </summary>
    public string? ServiceUrl { get; set; }

    [Required(ErrorMessage = "Object storage BucketName is required.")]
    public string BucketName { get; set; } = string.Empty;

    /// <summary>
    /// Static IAM access key ID. Leave both AccessKeyId and SecretAccessKey empty to use
    /// the AWS default credentials chain (IAM Role on EC2/ECS/EKS or local AWS profile).
    /// </summary>
    public string? AccessKeyId { get; set; }

    /// <summary>
    /// Static IAM secret access key paired with <see cref="AccessKeyId"/>.
    /// </summary>
    public string? SecretAccessKey { get; set; }

    [Required(ErrorMessage = "Object storage Region is required.")]
    public string Region { get; set; } = "ap-southeast-1";

    public StorageProvider Provider { get; set; } = StorageProvider.AwsS3;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var hasServiceUrl = !string.IsNullOrWhiteSpace(ServiceUrl);
        if (hasServiceUrl &&
            (!Uri.TryCreate(ServiceUrl, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            yield return new ValidationResult(
                "Object storage ServiceUrl must be a valid absolute HTTP or HTTPS URL.",
                [nameof(ServiceUrl)]);
        }

        if (!hasServiceUrl && !string.IsNullOrWhiteSpace(Region) && !AwsRegionPattern().IsMatch(Region.Trim()))
        {
            yield return new ValidationResult(
                "Object storage Region must be a valid AWS region code (e.g., ap-southeast-1) when ServiceUrl is not specified.",
                [nameof(Region)]);
        }

        var hasAccessKey = !string.IsNullOrWhiteSpace(AccessKeyId);
        var hasSecretKey = !string.IsNullOrWhiteSpace(SecretAccessKey);
        if (hasAccessKey != hasSecretKey)
        {
            yield return new ValidationResult(
                "Object storage AccessKeyId and SecretAccessKey must either both be set or both be omitted (for AWS IAM role credentials).",
                [nameof(AccessKeyId), nameof(SecretAccessKey)]);
        }
    }

    [GeneratedRegex(@"^[a-z]{2}(?:-[a-z]+)+-\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex AwsRegionPattern();
}
