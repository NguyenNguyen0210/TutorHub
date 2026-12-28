namespace TutorHub.Api.Contracts.Auth;

public record LogoutRequest(
    string RefreshToken
);
