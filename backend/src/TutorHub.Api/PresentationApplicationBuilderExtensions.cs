using TutorHub.Api.Authentication;
using TutorHub.Api.Cors;
using TutorHub.Api.DependencyInjection;
using TutorHub.Api.Development;
using TutorHub.Api.OpenApi;
using TutorHub.Api.HealthChecks;
using TutorHub.Api.Logging;
using TutorHub.Api.Realtime;

namespace TutorHub.Api;

internal static class PresentationApplicationBuilderExtensions
{
    internal static void UsePresentation(this WebApplication app)
    {
        app.UseForwardedHeaders();
        // CorrelationIdMiddleware runs before logging/exception handling so every downstream
        // log—including RequestLogging and GlobalExceptionHandler—executes inside its LogContext scope.
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UsePresentationRequestLogging();
        app.UseExceptionHandler();

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.UseDevelopmentSwagger();
        app.UseHttpsRedirectionWhenConfigured();

        app.UseRouting();
        app.UseCors();
        app.UseAuthentication();
        // Report quotas use the authenticated user ID before falling back to IP.
        app.UseRateLimiter();
        app.UseAuthorization();

        app.MapHealthCheckEndpoints();
        app.MapControllers();
        app.MapRealtimeHubs();
    }

    private static void UseHttpsRedirectionWhenConfigured(this WebApplication app)
    {
        // TLS terminates at the platform edge (Railway/Render), and the container only listens
        // on http://+:8080 (see Dockerfile). With no HTTPS endpoint configured, the redirect
        // middleware cannot resolve a port: it logs "Failed to determine the https port for
        // redirect" and answers 500 on every request. Only enable it when an HTTPS endpoint exists.
        var configuredUrls = app.Configuration["ASPNETCORE_URLS"]
            ?? app.Configuration["urls"]
            ?? string.Empty;
        var hasHttpsEndpoint =
            !string.IsNullOrWhiteSpace(app.Configuration["ASPNETCORE_HTTPS_PORT"])
            || !string.IsNullOrWhiteSpace(app.Configuration["HTTPS_PORT"])
            || configuredUrls.Contains("https://", StringComparison.OrdinalIgnoreCase);

        if (hasHttpsEndpoint)
        {
            app.UseHttpsRedirection();
        }
    }
}
