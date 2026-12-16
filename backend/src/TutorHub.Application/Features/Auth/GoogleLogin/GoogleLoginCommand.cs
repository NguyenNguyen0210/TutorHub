using FluentValidation;
using MediatR;
using TutorHub.Application.Features.Auth.DTOs;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed record GoogleLoginCommand(string IdToken, string? Role = null) : IRequest<AuthResponseDto>;

public sealed class GoogleLoginCommandValidator : AbstractValidator<GoogleLoginCommand>
{
    public GoogleLoginCommandValidator()
    {
        RuleFor(x => x.IdToken)
            .NotEmpty().WithMessage("Google ID token is required.");

        RuleFor(x => x.Role)
            .Must(role => string.IsNullOrWhiteSpace(role)
                || string.Equals(role.Trim(), "Student", StringComparison.OrdinalIgnoreCase)
                || string.Equals(role.Trim(), "Tutor", StringComparison.OrdinalIgnoreCase))
            .WithMessage("Role must be Student or Tutor.");
    }
}
