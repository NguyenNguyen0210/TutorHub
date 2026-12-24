using HealthChecks.Redis;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace TutorHub.Infrastructure.Redis;

internal sealed class RedisReadinessCheck(IConnectionMultiplexer? connection = null) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is null)
            return Task.FromResult(HealthCheckResult.Degraded("Redis connection is missing."));

        // The library's PingAsync calls do not observe the probe timeout or request cancellation.
        return new RedisHealthCheck(connection).CheckHealthAsync(context, cancellationToken)
            .WaitAsync(cancellationToken);
    }
}
