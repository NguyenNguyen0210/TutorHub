using FluentValidation;

namespace TutorHub.Application.Features.Conversations.SendMessage;

public class SendMessageCommandValidator : AbstractValidator<SendMessageCommand>
{
    public SendMessageCommandValidator()
    {
        RuleFor(x => x.ConversationId)
            .NotEmpty()
            .WithMessage("ConversationId is required.");

        RuleFor(x => x.Content)
            .NotEmpty()
            .Must(content => !string.IsNullOrWhiteSpace(content))
            .WithMessage("Message content is required.")
            .MaximumLength(4000)
            .WithMessage("Message content cannot exceed 4000 characters.");
    }
}
