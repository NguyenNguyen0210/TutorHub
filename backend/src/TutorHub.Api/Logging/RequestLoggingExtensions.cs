using Serilog;
using Serilog.Events;

namespace TutorHub.Api.Logging;

internal static class RequestLoggingExtensions
{
    internal static void UsePresentationRequestLogging(this WebApplication app)
    {
        // One summary log per HTTP request, inside CorrelationIdMiddleware's LogContext scope.
        // Healthy /health* probes are downgraded to Debug so orchestrator polling stays quiet,
        // while unhealthy/failing probes (5xx) still surface at Error.
        var threshold = int.TryParse(app.Configuration["Logging:SlowRequestThresholdMs"], out var ms) && ms > 0
            ? ms : 1000;
        app.UseSerilogRequestLogging(options =>
        {
            // Never log query strings (SignalR WebSocket handshakes pass ?access_token= on /hubs/*).
            options.IncludeQueryInRequestPath = false;
            options.MessageTemplate = "{RequestMethod} {Endpoint} -> {StatusCode} in {Elapsed:0.00} ms";

            options.GetLevel = (httpContext, elapsed, exception) =>
            {
                return LevelFor(httpContext.Response.StatusCode,
                    httpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase),
                    elapsed, threshold, exception);
            };

            options.EnrichDiagnosticContext = (context, http) =>
            {
                context.Set("CorrelationId", http.TraceIdentifier);
                var pattern = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
                context.Set("Endpoint", pattern is null ? "(unmatched)" : "/" + pattern.TrimStart('/'));
            };
        });
    }

    internal static LogEventLevel LevelFor(int status, bool health, double elapsed, int threshold, Exception? error)
    {
        if (error is not null || status >= 500 || (health && status >= 400)) return LogEventLevel.Error;
        if (health) return LogEventLevel.Debug;
        if (status is 401 or 403 or 429 || elapsed > threshold) return LogEventLevel.Warning;
        return LogEventLevel.Information;
    }
}
