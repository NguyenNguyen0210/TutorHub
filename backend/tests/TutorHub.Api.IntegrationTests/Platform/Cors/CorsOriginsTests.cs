using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TutorHub.Api;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// the API allows credentialed cross-origin calls, so the origin list must
/// be explicit (never a wildcard) and must exist outside Development, where an
/// empty policy would leave the deployed frontend unable to call the API at all.
/// </summary>
public class CorsOriginsTests
{
    private static IConfiguration BuildConfig(params (string Key, string? Value)[] values)
    {
        var dict = new Dictionary<string, string?>();
        foreach (var (key, value) in values)
        {
            dict[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    private static IHost BuildHost(IConfiguration configuration, string environmentName)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            EnvironmentName = environmentName
        });
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddPresentation(builder.Environment);

        return builder.Build();
    }

    private static IReadOnlyList<string> ResolvePolicyOrigins(IConfiguration configuration, string environmentName)
    {
        using var host = BuildHost(configuration, environmentName);
        var options = host.Services.GetRequiredService<IOptions<CorsOptions>>().Value;
        return options.GetPolicy(options.DefaultPolicyName)!.Origins.ToArray();
    }

    [Fact]
    public void Resolve_DevelopmentWithoutConfiguration_RequiresExplicitOrigins()
    {
        using var host = BuildHost(BuildConfig(), Environments.Development);
        Action act = () => host.Start();

        act.Should().Throw<OptionsValidationException>().WithMessage("*Cors:AllowedOrigins*");
    }

    [Fact]
    public void Resolve_OutsideDevelopmentWithoutOrigins_Throws()
    {
        Action act = () => ResolvePolicyOrigins(BuildConfig(), Environments.Production);

        act.Should().Throw<OptionsValidationException>().WithMessage("*Cors:AllowedOrigins*");
    }

    [Fact]
    public void Resolve_OutsideDevelopmentWithBlankEntriesOnly_Throws()
    {
        var config = BuildConfig(("Cors:AllowedOrigins", "   "));

        Action act = () => ResolvePolicyOrigins(config, Environments.Production);

        act.Should().Throw<OptionsValidationException>().WithMessage("*Cors:AllowedOrigins*");
    }

    [Fact]
    public void Resolve_WithIndexedOrigins_ReadsEveryEntry()
    {
        var config = BuildConfig(
            ("Cors:AllowedOrigins:0", "https://app.tutorhub.test"),
            ("Cors:AllowedOrigins:1", "https://admin.tutorhub.test"));

        var origins = ResolvePolicyOrigins(config, Environments.Production);

        origins.Should().Equal("https://app.tutorhub.test", "https://admin.tutorhub.test");
    }

    [Fact]
    public void Resolve_WithCommaSeparatedOrigins_SplitsEveryOrigin()
    {
        // This is the shape docker-compose passes through from .env.
        var config = BuildConfig(
            ("Cors:AllowedOrigins:0", "https://overridden.tutorhub.test"),
            ("Cors:AllowedOrigins", "https://app.tutorhub.test,https://admin.tutorhub.test"));

        var origins = ResolvePolicyOrigins(config, Environments.Production);

        origins.Should().Equal("https://app.tutorhub.test", "https://admin.tutorhub.test");
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://app.tutorhub.test/dashboard")]
    [InlineData("ftp://app.tutorhub.test")]
    public void Resolve_WithInvalidOrigin_Throws(string origin)
    {
        var config = BuildConfig(("Cors:AllowedOrigins", origin));

        Action act = () => ResolvePolicyOrigins(config, Environments.Production);

        act.Should().Throw<OptionsValidationException>().WithMessage("*wildcard*");
    }

    [Fact]
    public void Resolve_TrimsOriginsAndDropsBlanks()
    {
        var config = BuildConfig(
            ("Cors:AllowedOrigins:0", "  https://app.tutorhub.test "),
            ("Cors:AllowedOrigins:1", ""),
            ("Cors:AllowedOrigins:2", "https://admin.tutorhub.test"));

        var origins = ResolvePolicyOrigins(config, Environments.Production);

        origins.Should().Equal("https://app.tutorhub.test", "https://admin.tutorhub.test");
    }
}
