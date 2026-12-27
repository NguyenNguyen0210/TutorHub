using System.ComponentModel.DataAnnotations;

namespace TutorHub.Application.Common.Files;

/// <summary>
/// Application-level presigned URL lifetimes bound from the
/// <c>ObjectStorage</c> configuration section so Application handlers
/// never depend on Infrastructure options.
/// </summary>
public sealed class MediaUrlOptions
{
    public const string SectionName = "ObjectStorage";

    [Range(1, 1440, ErrorMessage = "Presigned URL expiration must be between 1 and 1440 minutes.")]
    public int PresignedUrlExpirationMinutes { get; set; } = 15;

    [Range(1, 1440, ErrorMessage = "Video URL expiration must be between 1 and 1440 minutes.")]
    public int VideoUrlExpirationMinutes { get; set; } = 60;

    public TimeSpan DefaultExpiration => TimeSpan.FromMinutes(PresignedUrlExpirationMinutes);
    public TimeSpan VideoExpiration => TimeSpan.FromMinutes(VideoUrlExpirationMinutes);
}
