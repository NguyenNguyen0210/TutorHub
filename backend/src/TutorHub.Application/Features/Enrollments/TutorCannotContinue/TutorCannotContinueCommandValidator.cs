using FluentValidation;

namespace TutorHub.Application.Features.Enrollments.TutorCannotContinue;

public class TutorCannotContinueCommandValidator : AbstractValidator<TutorCannotContinueCommand>
{
    public TutorCannotContinueCommandValidator()
    {
        RuleFor(x => x.EnrollmentId)
            .NotEmpty().WithMessage("EnrollmentId is required.");

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Reason is required.")
            .Must(r => r != null && r.Trim().Length >= 5).WithMessage("Reason must be at least 5 characters.")
            .Must(r => r == null || r.Trim().Length <= 500).WithMessage("Reason cannot exceed 500 characters.");
    }
}
