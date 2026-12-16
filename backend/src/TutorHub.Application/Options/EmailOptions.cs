using System.ComponentModel.DataAnnotations;

namespace TutorHub.Application.Options;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    [Required(ErrorMessage = "Email:SiteUrl is required.")]
    [Url(ErrorMessage = "Email:SiteUrl must be an absolute http/https URL.")]
    public string SiteUrl { get; set; } = string.Empty;

    public string NormalizedSiteUrl => SiteUrl.TrimEnd('/');
}
