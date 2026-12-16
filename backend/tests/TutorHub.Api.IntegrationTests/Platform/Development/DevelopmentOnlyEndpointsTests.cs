using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Api.Controllers.Dev;

namespace TutorHub.Api.IntegrationTests;

public class DevelopmentOnlyEndpointsTests
{
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Simulator_ReturnsNotFoundOutsideDevelopment(string environmentName)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(DevPaymentSimulatorController).Assembly);

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync(
            "/api/v1/dev/payments/simulate-ipn",
            new SimulateVnPayIpnRequest(Guid.NewGuid()));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
