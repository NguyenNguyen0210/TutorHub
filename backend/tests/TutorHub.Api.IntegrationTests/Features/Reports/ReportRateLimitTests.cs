using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;

namespace TutorHub.Api.IntegrationTests;

public class ReportRateLimitTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private WebApplicationFactory<Program> WithOnePermit() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:CreateReport:PermitLimit"] = "1",
                ["RateLimiting:AuthSensitive:PermitLimit"] = "1",
                ["RateLimiting:PasswordReset:PermitLimit"] = "1"
            })));

    // Empty POST bodies deliberately reach model validation (400) without creating any records.
    private static Task<HttpContext> Post(TestServer server, string path, string ip, string? token = null) =>
        server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = path;
            context.Request.ContentType = "application/json";
            if (token != null) context.Request.Headers.Authorization = $"Bearer {token}";
        });

    [Fact]
    public async Task ReportRoutes_ShareQuotaPerAuthenticatedUser_AcrossAddresses()
    {
        using var host = WithOnePermit();
        using var scope = host.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtService>();
        var (tutor, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var first = jwt.GenerateAccessToken(tutor);
        var second = jwt.GenerateAccessToken(admin);
        var booking = $"/api/v1/bookings/{Guid.NewGuid()}/reports";
        var user = $"/api/v1/users/{Guid.NewGuid()}/report";

        Assert.Equal(400, (await Post(host.Server, booking, "192.0.2.1", first)).Response.StatusCode);
        Assert.Equal(400, (await Post(host.Server, user, "192.0.2.1", second)).Response.StatusCode);
        var rejected = (await Post(host.Server, user, "192.0.2.2", first)).Response;
        Assert.Equal(429, rejected.StatusCode);
        Assert.True(rejected.Headers.ContainsKey("Retry-After"));
        using var body = await JsonDocument.ParseAsync(rejected.Body);
        Assert.False(body.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(401, (await Post(host.Server, booking, "192.0.2.1")).Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/forgot-password")]
    public async Task AnonymousAuthenticationEndpoints_KeepIpQuota(string path)
    {
        using var host = WithOnePermit();
        Assert.Equal(400, (await Post(host.Server, path, "192.0.2.1")).Response.StatusCode);
        Assert.Equal(429, (await Post(host.Server, path, "192.0.2.1")).Response.StatusCode);
        Assert.Equal(400, (await Post(host.Server, path, "192.0.2.2")).Response.StatusCode);
    }
}
