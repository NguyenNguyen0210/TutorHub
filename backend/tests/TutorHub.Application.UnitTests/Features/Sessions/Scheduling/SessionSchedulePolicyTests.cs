using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Options;

namespace TutorHub.Application.UnitTests.Features.Sessions.Scheduling;

public class SessionSchedulePolicyTests
{
    [Fact]
    public void RequireNotice_RejectsStartInsideNoticeWindow()
    {
        var policy = new SessionSchedulePolicy(OptionsWithNoticeHours(24), FixedClock(Utc(2026, 9, 26, 10, 0)));
        var ex = Assert.Throws<BadRequestException>(() =>
            policy.RequireSchedulable(Utc(2026, 9, 27, 9, 0), Utc(2026, 9, 27, 10, 0)));
        Assert.Contains(ex.Errors, e => e.Contains("24"));
    }

    [Fact]
    public void RequireSchedulable_AcceptsStartBeyondNoticeWindow()
    {
        var policy = new SessionSchedulePolicy(OptionsWithNoticeHours(24), FixedClock(Utc(2026, 9, 26, 10, 0)));

        // Exactly on the boundary (start == now + 24h) is allowed; beyond is allowed.
        policy.RequireSchedulable(Utc(2026, 9, 27, 10, 0), Utc(2026, 9, 27, 11, 0));
        policy.RequireSchedulable(Utc(2026, 9, 27, 11, 0), Utc(2026, 9, 27, 12, 0));
    }

    [Theory]
    [InlineData(2026, 9, 27, 10, 0, 2026, 9, 27, 10, 0)] // end == start
    [InlineData(2026, 9, 27, 11, 0, 2026, 9, 27, 10, 0)] // end < start
    public void RequireSchedulable_RejectsEndAtOrBeforeStart(
        int sY, int sM, int sD, int sH, int sMin,
        int eY, int eM, int eD, int eH, int eMin)
    {
        var policy = new SessionSchedulePolicy(OptionsWithNoticeHours(0), FixedClock(Utc(2026, 9, 26, 10, 0)));

        Assert.Throws<BadRequestException>(() =>
            policy.RequireSchedulable(Utc(sY, sM, sD, sH, sMin), Utc(eY, eM, eD, eH, eMin)));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void RequireSchedulable_RejectsNonUtcKind(DateTimeKind kind)
    {
        var policy = new SessionSchedulePolicy(OptionsWithNoticeHours(2), FixedClock(Utc(2026, 9, 26, 10, 0)));
        var start = new DateTime(2026, 9, 27, 10, 0, 0, kind);
        var end = new DateTime(2026, 9, 27, 11, 0, 0, kind);

        Assert.Throws<BadRequestException>(() => policy.RequireSchedulable(start, end));
    }

    [Fact]
    public void RequireDuration_EnforcesExactPackageMinutes()
    {
        var policy = new SessionSchedulePolicy(OptionsWithNoticeHours(2), FixedClock(Utc(2026, 9, 26, 10, 0)));
        policy.RequireDuration(Utc(2026, 9, 27, 10, 0), Utc(2026, 9, 27, 11, 0), 60);

        Assert.Throws<BadRequestException>(() =>
            policy.RequireDuration(Utc(2026, 9, 27, 10, 0), Utc(2026, 9, 27, 11, 30), 60));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("2", 2)]
    [InlineData("168", 168)]
    public void SchedulingOptions_BindAndValidate_AcceptsValidValues(string raw, int expected)
    {
        var options = BindSchedulingOptions(new Dictionary<string, string?> { ["Scheduling:MinimumNoticeHours"] = raw });
        options.MinimumNoticeHours.Should().Be(expected);
    }

    [Fact]
    public void SchedulingOptions_WhenKeyMissing_DefaultsTo2Hours()
    {
        var options = BindSchedulingOptions(new Dictionary<string, string?>());
        options.MinimumNoticeHours.Should().Be(2);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("169")]
    public void SchedulingOptions_WhenOutOfRange_FailsValidationOnStart(string raw)
    {
        var act = () => BindSchedulingOptions(new Dictionary<string, string?> { ["Scheduling:MinimumNoticeHours"] = raw });
        act.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void SchedulingOptions_WhenNonNumeric_ThrowsInvalidOperationOnBind()
    {
        var act = () => BindSchedulingOptions(new Dictionary<string, string?> { ["Scheduling:MinimumNoticeHours"] = "abc" });
        act.Should().Throw<InvalidOperationException>();
    }

    private static SchedulingOptions BindSchedulingOptions(Dictionary<string, string?> values)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddOptions<SchedulingOptions>()
            .BindConfiguration(SchedulingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<SchedulingOptions>>().Value;
    }

    private static IOptions<SchedulingOptions> OptionsWithNoticeHours(int hours) =>
        Microsoft.Extensions.Options.Options.Create(new SchedulingOptions { MinimumNoticeHours = hours });

    private static IClock FixedClock(DateTime now) => new FixedClockStub(now);

    private static DateTime Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class FixedClockStub(DateTime now) : IClock
    {
        public DateTime UtcNow => now;
    }
}
