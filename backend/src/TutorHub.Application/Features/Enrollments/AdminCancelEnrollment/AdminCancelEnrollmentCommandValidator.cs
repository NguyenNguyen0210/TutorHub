using FluentValidation;

namespace TutorHub.Application.Features.Enrollments.AdminCancelEnrollment;

public class AdminCancelEnrollmentCommandValidator : AbstractValidator<AdminCancelEnrollmentCommand>
{
    public AdminCancelEnrollmentCommandValidator()
    {
        RuleFor(x => x.EnrollmentId)
            .NotEmpty().WithMessage("EnrollmentId is required.");

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Administrative cancellation reason is required.")
            .Must(r => r != null && r.Trim().Length >= 5).WithMessage("Reason must be at least 5 characters.")
            .Must(r => r == null || r.Trim().Length <= 500).WithMessage("Reason cannot exceed 500 characters.");
    }
}
