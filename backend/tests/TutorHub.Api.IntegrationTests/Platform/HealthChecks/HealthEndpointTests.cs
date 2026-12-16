using System.Net;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Verifies the readiness contract against PostgreSQL and Redis.
/// </summary>
public class HealthEndpointTests : IntegrationTestBase
{
    public HealthEndpointTests(IntegrationWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Theory]
    [InlineData("/health/ready")]
    [InlineData("/health")]
    public async Task Readiness_ReportsHealthyDatabaseAndRedis(string path)
    {
        using var client = Factory.CreateClient();

        using var response = await client.GetAsync(path);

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
}
