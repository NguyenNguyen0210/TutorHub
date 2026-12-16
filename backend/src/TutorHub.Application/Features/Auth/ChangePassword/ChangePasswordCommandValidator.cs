using FluentValidation;
using TutorHub.Application.Features.Auth.Common;

namespace TutorHub.Application.Features.Auth.ChangePassword;

public class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("Current password is required.");

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage("New password is required.")
            .MinimumLength(PasswordPolicy.MinimumLength).WithMessage("New password must be at least {MinLength} characters long.")
            .Must(PasswordByteLimit.IsWithinBcryptByteLimit)
            .WithMessage("Password must not exceed 72 UTF-8 bytes.")
            .NotEqual(x => x.CurrentPassword).WithMessage("New password must be different from current password.");
    }
}
