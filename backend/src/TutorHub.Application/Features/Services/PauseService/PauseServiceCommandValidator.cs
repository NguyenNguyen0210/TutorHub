using FluentValidation;

namespace TutorHub.Application.Features.Services.PauseService;

public class PauseServiceCommandValidator : AbstractValidator<PauseServiceCommand>
{
    public PauseServiceCommandValidator()
    {
        RuleFor(x => x.ServiceId).NotEmpty();
    }
}
