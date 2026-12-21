using FluentAssertions;
using TutorHub.Domain.Services;
using Xunit;

namespace TutorHub.Domain.UnitTests.Services;

public class SessionSchedulingRulesTests
{
    private static readonly DateTime BaseTime = new(2026, 10, 25, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void IsValidTimeRange_WhenEndAfterStart_ReturnsTrue()
    {
        var start = BaseTime;
        var end = start.AddHours(1);

        SessionSchedulingRules.IsValidTimeRange(start, end).Should().BeTrue();
    }

    [Fact]
    public void IsValidTimeRange_WhenEndEqualsStart_ReturnsFalse()
    {
        var start = BaseTime;
        var end = start;

        SessionSchedulingRules.IsValidTimeRange(start, end).Should().BeFalse();
    }

    [Fact]
    public void IsValidTimeRange_WhenEndBeforeStart_ReturnsFalse()
    {
        var start = BaseTime;
        var end = start.AddMinutes(-1);

        SessionSchedulingRules.IsValidTimeRange(start, end).Should().BeFalse();
    }

    [Fact]
    public void HasSufficientNotice_WhenStartAtOrAfterNoticeThreshold_ReturnsTrue()
    {
        var now = BaseTime;
        var notice = TimeSpan.FromHours(2);

        // Exactly at notice threshold
        SessionSchedulingRules.HasSufficientNotice(now.AddHours(2), now, notice).Should().BeTrue();

        // More notice than required
        SessionSchedulingRules.HasSufficientNotice(now.AddHours(3), now, notice).Should().BeTrue();
    }

    [Fact]
    public void HasSufficientNotice_WhenStartBeforeNoticeThreshold_ReturnsFalse()
    {
        var now = BaseTime;
        var notice = TimeSpan.FromHours(2);

        // 1 second before notice threshold
        SessionSchedulingRules.HasSufficientNotice(now.AddHours(2).AddSeconds(-1), now, notice).Should().BeFalse();

        // Past start time
        SessionSchedulingRules.HasSufficientNotice(now.AddHours(-1), now, notice).Should().BeFalse();
    }

    [Fact]
    public void HasSufficientNotice_WhenZeroNotice_OnlyRequiresStartNotBeInPast()
    {
        var now = BaseTime;
        var notice = TimeSpan.Zero;

        SessionSchedulingRules.HasSufficientNotice(now, now, notice).Should().BeTrue();
        SessionSchedulingRules.HasSufficientNotice(now.AddMinutes(1), now, notice).Should().BeTrue();
        SessionSchedulingRules.HasSufficientNotice(now.AddMinutes(-1), now, notice).Should().BeFalse();
    }

    [Fact]
    public void IsValidDuration_WhenDurationMatchesMinutes_ReturnsTrue()
    {
        var start = BaseTime;
        var end = start.AddMinutes(60);

        SessionSchedulingRules.IsValidDuration(start, end, 60).Should().BeTrue();
    }

    [Theory]
    [InlineData(59)]
    [InlineData(61)]
    [InlineData(0)]
    public void IsValidDuration_WhenDurationDiffersFromMinutes_ReturnsFalse(int expectedDuration)
    {
        var start = BaseTime;
        var end = start.AddMinutes(60);

        SessionSchedulingRules.IsValidDuration(start, end, expectedDuration).Should().BeFalse();
    }
}

