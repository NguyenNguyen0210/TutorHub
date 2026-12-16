using FluentValidation;

namespace TutorHub.Application.Features.Enrollments.CancelEnrollment;

public class CancelEnrollmentCommandValidator : AbstractValidator<CancelEnrollmentCommand>
{
    public CancelEnrollmentCommandValidator()
    {
        RuleFor(x => x.EnrollmentId)
            .NotEmpty().WithMessage("EnrollmentId is required.");

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Cancellation reason is required.")
            .Must(r => r != null && r.Trim().Length >= 5).WithMessage("Cancellation reason must be at least 5 characters.")
            .Must(r => r == null || r.Trim().Length <= 500).WithMessage("Cancellation reason cannot exceed 500 characters.");
    }
}
