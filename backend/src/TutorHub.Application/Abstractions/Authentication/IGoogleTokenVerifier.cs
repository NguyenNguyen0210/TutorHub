namespace TutorHub.Application.Abstractions.Authentication;

/// <summary>
/// Verified identity claims extracted from a Google Identity Services ID Token.
/// </summary>
public sealed record GoogleUserIdentity(
    string Subject,
    string Email,
    bool EmailVerified,
    string? FullName,
    string? AvatarUrl);

/// <summary>
/// Isolates the <c>Google.Apis.Auth</c> SDK dependency behind a minimal Application port.
/// </summary>
public interface IGoogleTokenVerifier
{
    bool IsConfigured { get; }
    string? ClientId { get; }

    Task<GoogleUserIdentity> VerifyAsync(string idToken, CancellationToken cancellationToken = default);
}
