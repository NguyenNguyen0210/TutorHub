using FluentValidation;
using MediatR;
using TutorHub.Application.Features.Auth.DTOs;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed record LinkGoogleAccountCommand(string IdToken, string Password) : IRequest<AuthResponseDto>;
