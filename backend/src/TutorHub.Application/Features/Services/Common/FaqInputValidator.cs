using FluentValidation;
using TutorHub.Application.Features.Services.DTOs;

namespace TutorHub.Application.Features.Services.Common;

public class FaqInputValidator : AbstractValidator<FaqInput>
{
    public FaqInputValidator()
    {
        RuleFor(x => x.Question)
            .NotEmpty().WithMessage("FAQ question is required.")
            .MaximumLength(300).WithMessage("FAQ question cannot exceed 300 characters.");

        RuleFor(x => x.Answer)
            .NotEmpty().WithMessage("FAQ answer is required.")
            .MaximumLength(2000).WithMessage("FAQ answer cannot exceed 2000 characters.");
    }
}
