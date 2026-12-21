using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using TutorHub.Infrastructure.HealthChecks;

namespace TutorHub.Infrastructure.Redis;

internal static class RedisServiceCollectionExtensions
{
    internal static void AddRedisServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var redis = configuration.GetSection(RedisOptions.SectionName).Get<RedisOptions>() ?? new RedisOptions();
        var connection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(connection))
            redis.ConnectionString = connection;

        if (string.IsNullOrWhiteSpace(redis.ConnectionString))
        {
            if (!environment.IsDevelopment())
                throw new InvalidOperationException(
                    "Redis connection string is required outside Development. Set ConnectionStrings:Redis or Redis:ConnectionString.");

            redis.ConnectionString = "localhost:6379";
        }

        services.AddOptions<RedisOptions>().Configure(options =>
        {
            options.ConnectionString = redis.ConnectionString;
            options.InstanceName = redis.InstanceName;
        });

        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redis.ConnectionString);
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        });

        services.AddHealthChecks()
            .AddCheck<RedisHealthCheck>("redis", tags: [HealthCheckTags.Ready]);
    }
}
