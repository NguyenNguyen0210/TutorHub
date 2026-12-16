using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TutorHub.Api.IntegrationTests;

public class HealthProbeTests(ApiBootFactory factory) : IClassFixture<ApiBootFactory>
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task Probes_OnlyReadinessDependsOnTaggedChecks(bool databaseHealthy, HttpStatusCode expectedReadinessStatus)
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
                        var healthy = registration.Name != "database" || databaseHealthy;
                        options.Registrations.Add(new HealthCheckRegistration(
                            registration.Name,
                            new StubHealthCheck(healthy),
                            registration.FailureStatus,
                            registration.Tags));
                    }

                    options.Registrations.Add(new HealthCheckRegistration(
                        "optional", new StubHealthCheck(false), failureStatus: null, tags: []));
                });
            });
        });
        using var client = host.CreateClient();

        foreach (var path in new[] { "/health/ready", "/health" })
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(expectedReadinessStatus);

            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var checks = payload.RootElement.GetProperty("checks");
            checks.EnumerateObject().Select(check => check.Name).Should().BeEquivalentTo("database", "redis");
            checks.GetProperty("database").GetProperty("status").GetString()
                .Should().Be(databaseHealthy ? "Healthy" : "Unhealthy");
        }

        using var live = await client.GetAsync("/health/live");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        using var livePayload = JsonDocument.Parse(await live.Content.ReadAsStringAsync());
        livePayload.RootElement.GetProperty("checks").EnumerateObject().Should().BeEmpty();
    }

    private sealed class StubHealthCheck(bool healthy) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
            => Task.FromResult(healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());
    }
}
