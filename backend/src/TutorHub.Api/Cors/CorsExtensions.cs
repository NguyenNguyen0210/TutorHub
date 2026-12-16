using Microsoft.Extensions.Options;
using TutorHub.Api.Logging;
using TutorHub.Api.Cors;
using FrameworkCorsOptions = Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions;

namespace TutorHub.Api.Cors;

internal static class CorsExtensions
{
    private const string AllowedOriginsKey =
        CorsOriginOptions.SectionName + ":" + nameof(CorsOriginOptions.AllowedOrigins);

    internal static void AddConfiguredCors(this IServiceCollection services)
    {
        services.AddOptions<CorsOriginOptions>()
            .BindConfiguration(CorsOriginOptions.SectionName)
            .PostConfigure<IConfiguration>((options, configuration) =>
            {
                // Compose passes a comma-separated scalar. An explicit scalar replaces the bound array.
                var entries = configuration[AllowedOriginsKey] is { } value
                    ? [value]
                    : options.AllowedOrigins;

                options.AllowedOrigins = entries
                    .SelectMany(entry => entry.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .ToArray();
            })
            .Validate(options => options.AllowedOrigins.Length > 0,
                $"{AllowedOriginsKey} must list at least one frontend origin.")
            .Validate(options => options.AllowedOrigins.All(IsHttpOrigin),
                $"{AllowedOriginsKey} must list explicit HTTP or HTTPS origins without wildcard, path, query, or fragment.")
            .ValidateOnStart();

        services.AddCors();
        services.AddOptions<FrameworkCorsOptions>()
            .Configure<IOptions<CorsOriginOptions>>((options, origins) =>
            {
                options.AddDefaultPolicy(policy => policy
                    .WithOrigins(origins.Value.AllowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials()
                    .WithExposedHeaders(CorrelationIdMiddleware.CorrelationIdHeader));
            });
    }

    private static bool IsHttpOrigin(string value) =>
        !value.Contains('*') &&
        !value.EndsWith('/') &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.IsWellFormedOriginalString() &&
        uri.Scheme is "http" or "https" &&
        uri.AbsolutePath == "/" &&
        uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 &&
        uri.Fragment.Length == 0;
}
