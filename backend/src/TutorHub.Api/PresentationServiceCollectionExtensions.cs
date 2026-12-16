using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using TutorHub.Api.Authentication;
using TutorHub.Api.Cors;
using TutorHub.Api.DependencyInjection;
using TutorHub.Api.Development;
using TutorHub.Api.OpenApi;
using TutorHub.Api.Exceptions;
using TutorHub.Api.Logging;
using TutorHub.Api.Realtime;
using TutorHub.Api.Security;
using TutorHub.Application.Abstractions.Authentication;

namespace TutorHub.Api;

public static class PresentationServiceCollectionExtensions
{
    public static WebApplicationBuilder AddPresentation(this WebApplicationBuilder builder)
    {
        builder.AddDevelopmentEnvironment();
        builder.AddPresentationLogging();
        builder.Services.AddPresentation(builder.Environment);

        return builder;
    }

    public static IServiceCollection AddPresentation(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddProblemDetails();
        services.AddPresentationControllers();
        services.AddPresentationAuthentication(environment);
        services.AddPresentationRealtime();
        services.AddPresentationSwagger();
        services.AddConfiguredCors();
        services.AddPresentationRateLimiting();
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;

                var knownProxies = configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
                foreach (var rawProxy in knownProxies)
                {
                    if (!string.IsNullOrWhiteSpace(rawProxy) && IPAddress.TryParse(rawProxy.Trim(), out var ip))
                    {
                        options.KnownProxies.Add(ip);
                    }
                }

                var knownNetworks = configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [];
                foreach (var rawNetwork in knownNetworks)
                {
                    if (string.IsNullOrWhiteSpace(rawNetwork)) continue;
                    var parts = rawNetwork.Trim().Split('/', 2);
                    if (parts.Length == 2
                        && IPAddress.TryParse(parts[0], out var prefix)
                        && int.TryParse(parts[1], out var prefixLength))
                    {
                        options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, prefixLength));
                    }
                }
            });

        return services;
    }
}
