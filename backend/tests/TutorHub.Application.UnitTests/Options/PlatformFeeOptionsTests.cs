using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Options;
using Xunit;

namespace TutorHub.Application.UnitTests.Options;

public class PlatformFeeOptionsTests
{
    private static PlatformFeeOptions BindAndValidate(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<PlatformFeeOptions>()
            .BindConfiguration(PlatformFeeOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<PlatformFeeOptions>>().Value;
    }

    [Theory]
    [InlineData("0", 0.0)]
    [InlineData("0.10", 0.10)]
    [InlineData("0.1234", 0.1234)]
    [InlineData("0.9999", 0.9999)]
    public void BindConfiguration_WithValidRates_Succeeds(string rawValue, double expected)
    {
        var options = BindAndValidate(new Dictionary<string, string?> { ["PlatformFee:Rate"] = rawValue });
        options.Rate.Should().Be((decimal)expected);
    }

    [Fact]
    public void BindConfiguration_WhenMissing_ThrowsOptionsValidationExceptionWithoutSilentDefault()
    {
        var act = () => BindAndValidate(new Dictionary<string, string?>());
        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*PlatformFee:Rate is required*");
    }

    [Fact]
    public void BindConfiguration_WhenLegacyFlatKeyOnly_DoesNotBind()
    {
        var act = () => BindAndValidate(new Dictionary<string, string?> { ["PlatformFeeRate"] = "0.10" });
        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*PlatformFee:Rate is required*");
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.0")]
    [InlineData("1.5")]
    [InlineData("0.12345")]
    public void BindConfiguration_WithOutOfRangeOrExcessPrecision_ThrowsOptionsValidationException(string rawValue)
    {
        var act = () => BindAndValidate(new Dictionary<string, string?> { ["PlatformFee:Rate"] = rawValue });
        act.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void BindConfiguration_WithNonNumericString_ThrowsInvalidOperationException()
    {
        var act = () => BindAndValidate(new Dictionary<string, string?> { ["PlatformFee:Rate"] = "ten-percent" });
        act.Should().Throw<InvalidOperationException>();
    }
}
