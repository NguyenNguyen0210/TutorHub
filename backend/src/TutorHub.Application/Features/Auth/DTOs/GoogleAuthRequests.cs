namespace TutorHub.Application.Features.Auth.DTOs;

public sealed record GoogleLoginRequest(string IdToken, string? Role = null);

public sealed record LinkGoogleAccountRequest(string IdToken, string Password);
