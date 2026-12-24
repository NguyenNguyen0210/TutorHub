using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TutorHub.Api.HealthChecks;

public static class HealthCheckResponseWriter
{
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        // HealthCheckService logs failures internally. Keep diagnostics out of HTTP responses.
        return context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            durationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.ToDictionary(
                entry => entry.Key,
                entry => new { status = entry.Value.Status.ToString() })
        });
    }
}
