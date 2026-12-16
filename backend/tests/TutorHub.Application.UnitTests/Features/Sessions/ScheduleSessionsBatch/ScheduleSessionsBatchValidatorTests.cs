using FluentAssertions;
using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Sessions.ScheduleSessionsBatch;

public class ScheduleSessionsBatchValidatorTests
{
    private readonly ScheduleSessionsBatchValidator _validator = new();

    [Fact]
    public void Validate_ValidUtcBatch_Passes()
    {
        var start = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc);
        var command = new ScheduleSessionsBatchCommand(new List<SessionScheduleItem>
        {
            new(Guid.NewGuid(), start, start.AddHours(1)),
            new(Guid.NewGuid(), start.AddHours(1), start.AddHours(2))
        });

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Validate_NonUtcStartOrEnd_FailsBeforeTransaction(DateTimeKind kind)
    {
        var start = new DateTime(2026, 10, 1, 10, 0, 0, kind);
        var command = new ScheduleSessionsBatchCommand(new List<SessionScheduleItem>
        {
            new(Guid.NewGuid(), start, start.AddHours(1))
        });

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage.Contains("UTC"));
    }

    [Fact]
    public void Validate_EndAtNotAfterStartAt_FailsBeforeTransaction()
    {
        var start = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc);
        var command = new ScheduleSessionsBatchCommand(new List<SessionScheduleItem>
        {
            new(Guid.NewGuid(), start, start)
        });

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage.Contains("greater than start time"));
    }
}
