namespace TutorHub.Api.Contracts.Auth;

public sealed record GoogleLoginRequest(string IdToken, string? Role = null);
