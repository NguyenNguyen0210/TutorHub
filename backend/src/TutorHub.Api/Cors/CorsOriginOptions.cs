namespace TutorHub.Api.Cors;

internal sealed class CorsOriginOptions
{
    public const string SectionName = "Cors";

    public string[] AllowedOrigins { get; set; } = [];
}
