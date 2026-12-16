using FluentValidation;

namespace TutorHub.Application.Features.Conversations.SendMessage;

public class SendMessageCommandValidator : AbstractValidator<SendMessageCommand>
{
    public SendMessageCommandValidator()
    {
        RuleFor(x => x.ConversationId)
            .NotEmpty()
            .WithMessage("ConversationId is required.");

        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.Content) || !string.IsNullOrWhiteSpace(x.AttachmentKey))
            .WithMessage("Message must contain either text content or an attachment.");

        RuleFor(x => x.Content)
            .MaximumLength(4000)
            .WithMessage("Message content cannot exceed 4000 characters.");

        RuleFor(x => x.AttachmentKey)
            .MaximumLength(512)
            .When(x => !string.IsNullOrWhiteSpace(x.AttachmentKey));
    }
}
