using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace TutorHub.Infrastructure.Redis;

internal sealed class RedisReadinessCheck(IConnectionMultiplexer? connection = null) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is null)
            return HealthCheckResult.Degraded("Redis connection is missing.");

        try
        {
            await connection.GetDatabase().PingAsync().WaitAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded("Redis ping failed.", ex);
        }
    }
}
