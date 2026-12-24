using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Persistence;

internal static class PersistenceServiceCollectionExtensions
{
    internal static void AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                configuration.GetConnectionString("DefaultConnection"),
                npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        AddRedisServices(services, configuration, environment);

        services.AddHealthChecks()
            .AddDbContextCheck<AppDbContext>("database", tags: ["ready"])
            .AddCheck<RedisReadinessCheck>("redis", failureStatus: HealthStatus.Degraded,
                tags: ["ready"], timeout: TimeSpan.FromSeconds(2));
    }

    private static void AddRedisServices(
        IServiceCollection services,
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
    }
}
