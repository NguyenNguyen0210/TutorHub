using FluentValidation;

namespace TutorHub.Application.Features.Services.PublishService;

public class PublishServiceCommandValidator : AbstractValidator<PublishServiceCommand>
{
    public PublishServiceCommandValidator()
    {
        RuleFor(x => x.ServiceId).NotEmpty();
    }
}
