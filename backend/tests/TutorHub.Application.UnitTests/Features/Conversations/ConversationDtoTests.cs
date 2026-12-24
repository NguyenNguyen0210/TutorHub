using FluentAssertions;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Conversations.SendMessage;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Conversations;

public class ConversationDtoTests
{
    [Fact]
    public void FormatPreview_TrimsAndTruncatesContentTo100Characters()
    {
        var longContent = "  " + new string('A', 250) + "  ";

        var preview = ConversationDto.FormatPreview(longContent);

        preview.Should().HaveLength(100);
        preview.Should().Be(new string('A', 100));
    }

    [Fact]
    public void FormatPreview_WhenContentIsBlank_ReturnsEmptyString()
    {
        ConversationDto.FormatPreview("   ").Should().BeEmpty();
        ConversationDto.FormatPreview(null).Should().BeEmpty();
    }

    [Fact]
    public void SendMessageValidator_RequiresNonEmptyContentWithin4000Characters()
    {
        var validator = new SendMessageCommandValidator();
        var convId = Guid.NewGuid();

        validator.Validate(new SendMessageCommand(convId, "Hello tutor")).IsValid.Should().BeTrue();
        validator.Validate(new SendMessageCommand(convId, new string('a', 4000))).IsValid.Should().BeTrue();

        var blank = validator.Validate(new SendMessageCommand(convId, "   "));
        blank.IsValid.Should().BeFalse();
        blank.Errors.Should().Contain(e => e.PropertyName == nameof(SendMessageCommand.Content));

        var tooLong = validator.Validate(new SendMessageCommand(convId, new string('a', 4001)));
        tooLong.IsValid.Should().BeFalse();
        tooLong.Errors.Should().Contain(e => e.PropertyName == nameof(SendMessageCommand.Content));
    }
}
