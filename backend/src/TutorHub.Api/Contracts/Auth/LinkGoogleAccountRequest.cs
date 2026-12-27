namespace TutorHub.Api.Contracts.Auth;

public sealed record LinkGoogleAccountRequest(string IdToken, string Password);
