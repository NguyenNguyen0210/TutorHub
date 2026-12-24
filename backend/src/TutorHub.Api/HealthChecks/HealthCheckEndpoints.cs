using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace TutorHub.Api.HealthChecks;

internal static class HealthCheckEndpoints
{
    internal static void MapHealthCheckEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var readiness = new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        };
        var liveness = new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        };
        endpoints.MapHealthChecks("/health/ready", readiness);
        endpoints.MapHealthChecks("/health/live", liveness);
    }
}
