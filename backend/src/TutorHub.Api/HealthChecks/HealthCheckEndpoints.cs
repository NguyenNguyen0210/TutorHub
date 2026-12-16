using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using TutorHub.Infrastructure.HealthChecks;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Api.HealthChecks;

internal static class HealthCheckEndpoints
{
    internal static void MapHealthCheckEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var readiness = new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(HealthCheckTags.Ready),
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        };

        endpoints.MapHealthChecks("/health/ready", readiness);
        endpoints.MapHealthChecks("/health", readiness);
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        });
    }
}
