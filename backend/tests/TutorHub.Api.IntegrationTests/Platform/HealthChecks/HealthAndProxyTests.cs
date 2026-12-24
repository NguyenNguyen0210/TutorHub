using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

public class ForwardedHeadersTests(ApiBootFactory factory) : IClassFixture<ApiBootFactory>
{
    [Fact]
    public async Task UntrustedProxy_CannotSpoofForwardedFor()
    {
        IPAddress? observedIp = null;
        string? observedScheme = null;

        using var customFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(
                    IPAddress.Parse("203.0.113.10"),
                    ctx =>
                    {
                        observedIp = ctx.Connection.RemoteIpAddress;
                        observedScheme = ctx.Request.Scheme;
                    }));
            });
        });

        using var client = customFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        req.Headers.Add("X-Forwarded-For", "198.51.100.77");
        req.Headers.Add("X-Forwarded-Proto", "https");

        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        observedIp.Should().Be(IPAddress.Parse("203.0.113.10"));
        observedScheme.Should().Be("http");
    }

    [Fact]
    public async Task ConfiguredKnownProxy_IsHonoredByForwardedHeadersMiddleware()
    {
        IPAddress? observedIp = null;
        string? observedScheme = null;

        using var customFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ReverseProxy:KnownProxies:0"] = "10.0.0.5"
                });
            });
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(
                    IPAddress.Parse("10.0.0.5"),
                    ctx =>
                    {
                        observedIp = ctx.Connection.RemoteIpAddress;
                        observedScheme = ctx.Request.Scheme;
                    }));
            });
        });

        using var client = customFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        req.Headers.Add("X-Forwarded-For", "198.51.100.42");
        req.Headers.Add("X-Forwarded-Proto", "https");

        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        observedIp.Should().Be(IPAddress.Parse("198.51.100.42"));
        observedScheme.Should().Be("https");
    }

    private sealed class RemoteIpStartupFilter(IPAddress remoteIp, Action<Microsoft.AspNetCore.Http.HttpContext>? capture = null)
        : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = remoteIp;
                await nextMiddleware();
                capture?.Invoke(ctx);
            });
            next(app);
        };
    }
}

/// <summary>
/// Verifies the readiness contract against PostgreSQL and Redis.
/// </summary>
public class HealthEndpointTests : IntegrationTestBase
{
    public HealthEndpointTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task Readiness_ReportsHealthyDatabaseAndRedis()
    {
        using var client = Factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("status").GetString().Should().Be("Healthy");

        var checks = document.RootElement.GetProperty("checks");
        checks.EnumerateObject().Select(check => check.Name).Should().BeEquivalentTo("database", "redis");
        checks.TryGetProperty("database", out var database).Should().BeTrue();
        database.GetProperty("status").GetString().Should().Be("Healthy");

        checks.TryGetProperty("redis", out var redis).Should().BeTrue();
        redis.GetProperty("status").GetString().Should().Be("Healthy");
    }

    [Fact]
    public async Task UnreachableDatabase_FailsReadinessButKeepsLiveness()
    {
        var connection = new NpgsqlConnectionStringBuilder(IntegrationWebApplicationFactory.IntegrationConnectionString)
        {
            Database = $"missing_{Guid.NewGuid():N}",
            Pooling = false
        };
        using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connection.ConnectionString))));
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/ready");
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var checks = document.RootElement.GetProperty("checks");
        checks.GetProperty("database").GetProperty("status").GetString().Should().Be("Unhealthy");
        checks.GetProperty("redis").GetProperty("status").GetString().Should().Be("Healthy");

        using var live = await client.GetAsync("/health/live");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

public class HealthProbeTests(ApiBootFactory factory) : IClassFixture<ApiBootFactory>
{
    [Fact]
    public async Task RemovedHealthAlias_ReturnsNotFound()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false, false, "Healthy", HttpStatusCode.OK)]
    [InlineData(false, true, "Degraded", HttpStatusCode.OK)]
    [InlineData(true, false, "Unhealthy", HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, true, "Unhealthy", HttpStatusCode.ServiceUnavailable)]
    public async Task Probes_OnlyReadinessDependsOnTaggedChecks(
        bool databaseDown, bool redisDown, string status, HttpStatusCode expectedReadinessStatus)
    {
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    var registrations = options.Registrations.ToArray();
                    options.Registrations.Clear();
                    foreach (var registration in registrations)
                    {
                        var failed = registration.Name == "database" ? databaseDown : redisDown;
                        options.Registrations.Add(new HealthCheckRegistration(
                            registration.Name,
                            new StubHealthCheck(failed),
                            registration.FailureStatus,
                            registration.Tags));
                    }

                    options.Registrations.Add(new HealthCheckRegistration(
                        "optional", new StubHealthCheck(true), failureStatus: null, tags: []));
                });
            });
        });
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/ready");
        response.StatusCode.Should().Be(expectedReadinessStatus);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("internal-host").And.NotContain("private-error");
        using var payload = JsonDocument.Parse(body);
        payload.RootElement.EnumerateObject().Select(field => field.Name)
            .Should().BeEquivalentTo("status", "durationMs", "checks");
        payload.RootElement.GetProperty("status").GetString()
            .Should().Be(status);
        payload.RootElement.GetProperty("durationMs").GetDouble().Should().BeGreaterThanOrEqualTo(0);
        var checks = payload.RootElement.GetProperty("checks");
        checks.EnumerateObject().Select(check => check.Name).Should().BeEquivalentTo("database", "redis");
        foreach (var check in checks.EnumerateObject())
            check.Value.EnumerateObject().Select(field => field.Name).Should().Equal("status");
        checks.GetProperty("database").GetProperty("status").GetString().Should().Be(databaseDown ? "Unhealthy" : "Healthy");
        checks.GetProperty("redis").GetProperty("status").GetString().Should().Be(redisDown ? "Degraded" : "Healthy");

        using var live = await client.GetAsync("/health/live");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        using var livePayload = JsonDocument.Parse(await live.Content.ReadAsStringAsync());
        livePayload.RootElement.GetProperty("checks").EnumerateObject().Should().BeEmpty();
    }

    private sealed class StubHealthCheck(bool failed) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
            => Task.FromResult(!failed
                ? HealthCheckResult.Healthy("internal-host")
                : new HealthCheckResult(context.Registration.FailureStatus, "internal-host", new InvalidOperationException("private-error")));
    }
}
