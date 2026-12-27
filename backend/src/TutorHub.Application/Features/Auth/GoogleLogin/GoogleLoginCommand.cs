using FluentValidation;
using MediatR;
using TutorHub.Application.Features.Auth.DTOs;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed record GoogleLoginCommand(string IdToken, string? Role = null) : IRequest<AuthResponseDto>;
