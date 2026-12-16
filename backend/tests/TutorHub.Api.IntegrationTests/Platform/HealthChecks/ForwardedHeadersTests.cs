using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
