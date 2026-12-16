using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Common.Security;
using TutorHub.Infrastructure.Authentication.External;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.Caching;
using TutorHub.Infrastructure.HealthChecks;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Infrastructure.Redis;

internal static class RedisServiceCollectionExtensions
{
    internal static void AddRedisServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Redis is required for caching, password-reset OTPs, and SignalR.
        // ConnectionStrings:Redis wins; Redis:ConnectionString is the fallback.
        // Localhost fallback is permitted in Development only.
        var redis = new RedisOptions();
        configuration.GetSection(RedisOptions.SectionName).Bind(redis);
        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            redis.ConnectionString = redisConnectionString;
        }
        else if (string.IsNullOrWhiteSpace(redis.ConnectionString) && environment.IsDevelopment())
        {
            redis.ConnectionString = "localhost:6379";
        }

        services.AddOptions<RedisOptions>()
            .Configure(o =>
            {
                configuration.GetSection(RedisOptions.SectionName).Bind(o);
                var connectionString = configuration.GetConnectionString("Redis");
                if (!string.IsNullOrWhiteSpace(connectionString))
                {
                    o.ConnectionString = connectionString;
                }
                else if (string.IsNullOrWhiteSpace(o.ConnectionString) && environment.IsDevelopment())
                {
                    o.ConnectionString = "localhost:6379";
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (string.IsNullOrWhiteSpace(redis.ConnectionString))
        {
            throw new InvalidOperationException(
                "Redis connection string is required outside Development. Set ConnectionStrings:Redis or Redis:ConnectionString.");
        }

        var redisConnStr = redis.ConnectionString;

        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = redisConnStr;
            options.InstanceName = redis.NormalizedInstancePrefix;
        });

        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var multiplexerOptions = ConfigurationOptions.Parse(redisConnStr);
            multiplexerOptions.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(multiplexerOptions);
        });

        services.AddHealthChecks()
            .AddCheck<RedisHealthCheck>("redis", tags: [HealthCheckTags.Ready]);

        services.TryAddSingleton(TimeProvider.System);

        // HybridCache (L1 Memory + L2 StackExchangeRedisCache above) for public read-through caching
        services.AddHybridCache();
        services.AddSingleton<IServiceDetailCacheService, ServiceDetailCacheService>();
        services.AddSingleton<ITutorProfileCacheService, TutorProfileCacheService>();

        // Redis SignalR Backplane
        var signalR = services.AddSignalR();
        signalR.AddStackExchangeRedis(redisConnStr, o =>
        {
            o.Configuration.ChannelPrefix = RedisChannel.Literal(redis.SignalRChannelPrefix);
            o.Configuration.AbortOnConnectFail = false;
        });
    }
}
