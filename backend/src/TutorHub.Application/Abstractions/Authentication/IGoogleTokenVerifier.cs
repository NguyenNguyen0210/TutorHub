namespace TutorHub.Application.Abstractions.Authentication;

/// <summary>
/// Verified and normalized identity claims extracted from a Google Identity Services ID Token.
/// Guaranteed by <see cref="IGoogleTokenVerifier"/> to have a verified, trimmed lowercase email
/// and a non-empty trimmed subject.
/// </summary>
public sealed record GoogleUserIdentity(
    string Subject,
    string Email,
    string? FullName,
    string? AvatarUrl);

/// <summary>
/// Isolates the <c>Google.Apis.Auth</c> SDK dependency behind a minimal Application port.
/// Implementations must reject unverified emails and normalize returned claims.
/// </summary>
public interface IGoogleTokenVerifier
{
    Task<GoogleUserIdentity> VerifyAsync(string idToken, CancellationToken cancellationToken = default);
}
