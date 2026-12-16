using FluentValidation;
using TutorHub.Application.Features.Auth.Common;

namespace TutorHub.Application.Features.Auth.ResetPassword;

public class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email không được để trống.")
            .EmailAddress().WithMessage("Email không đúng định dạng.");

        RuleFor(x => x.ResetToken)
            .NotEmpty().WithMessage("Mã xác thực phiên đặt lại mật khẩu (Reset Token) không được để trống.");

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage("Mật khẩu mới không được để trống.")
            .MinimumLength(PasswordPolicy.MinimumLength).WithMessage("Mật khẩu mới phải có ít nhất {MinLength} ký tự.")
            .Must(PasswordByteLimit.IsWithinBcryptByteLimit)
            .WithMessage("Password must not exceed 72 UTF-8 bytes.")
            .Matches(@"[A-Z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ hoa.")
            .Matches(@"[a-z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ thường.")
            .Matches(@"[0-9]").WithMessage("Mật khẩu phải chứa ít nhất một chữ số.");
    }
}
