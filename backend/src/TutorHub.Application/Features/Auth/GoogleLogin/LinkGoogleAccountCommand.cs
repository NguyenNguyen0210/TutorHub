using FluentValidation;
using MediatR;
using TutorHub.Application.Features.Auth.DTOs;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed record LinkGoogleAccountCommand(string IdToken, string Password) : IRequest<AuthResponseDto>;

public sealed class LinkGoogleAccountCommandValidator : AbstractValidator<LinkGoogleAccountCommand>
{
    public LinkGoogleAccountCommandValidator()
    {
        RuleFor(x => x.IdToken)
            .NotEmpty().WithMessage("Google ID token is required.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Vui lòng nhập mật khẩu tài khoản TutorHub để xác minh.");
    }
}
