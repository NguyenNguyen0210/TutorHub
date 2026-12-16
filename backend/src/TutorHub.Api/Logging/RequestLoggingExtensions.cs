using System.Security.Claims;
using Serilog;
using Serilog.Events;

namespace TutorHub.Api.Logging;

internal static class RequestLoggingExtensions
{
    private const double SlowRequestThresholdMs = 1000.0;

    internal static void UsePresentationRequestLogging(this WebApplication app)
    {
        // One summary log per HTTP request, inside CorrelationIdMiddleware's LogContext scope.
        // Healthy /health* probes are downgraded to Debug so orchestrator polling stays quiet,
        // while unhealthy/failing probes (5xx) still surface at Error.
        app.UseSerilogRequestLogging(options =>
        {
            // Never log query strings (SignalR WebSocket handshakes pass ?access_token= on /hubs/*).
            options.IncludeQueryInRequestPath = false;
            options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.00} ms";

            options.GetLevel = (httpContext, elapsed, exception) =>
            {
                if (exception is not null || httpContext.Response.StatusCode >= 500)
                {
                    return LogEventLevel.Error;
                }

                if (httpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) &&
                    httpContext.Response.StatusCode < 400)
                {
                    return LogEventLevel.Debug;
                }

                if (elapsed > SlowRequestThresholdMs)
                {
                    return LogEventLevel.Warning;
                }

                return LogEventLevel.Information;
            };

            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                var correlationId = httpContext.TraceIdentifier;
                if (!string.IsNullOrWhiteSpace(correlationId))
                {
                    diagnosticContext.Set("CorrelationId", correlationId);
                }

                var endpointPattern = (httpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
                if (!string.IsNullOrWhiteSpace(endpointPattern))
                {
                    diagnosticContext.Set("Endpoint", endpointPattern);
                }

                var user = httpContext.User;
                if (user.Identity?.IsAuthenticated == true)
                {
                    var userId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                        ?? user.FindFirst("sub")?.Value;
                    var role = user.FindFirst(ClaimTypes.Role)?.Value;

                    if (!string.IsNullOrEmpty(userId))
                    {
                        diagnosticContext.Set("UserId", userId);
                    }

                    if (!string.IsNullOrEmpty(role))
                    {
                        diagnosticContext.Set("UserRole", role);
                    }
                }
            };
        });
    }
}
