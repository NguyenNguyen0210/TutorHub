using Google.Apis.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Options;

namespace TutorHub.Infrastructure.Authentication.External;

/// <summary>
/// Verifies Google ID Tokens issued by Google Identity Services (<c>@react-oauth/google</c>)
/// using the official <c>Google.Apis.Auth</c> SDK (<see cref="GoogleJsonWebSignature.ValidateAsync"/>).
/// </summary>
public sealed class GoogleTokenVerifier : IGoogleTokenVerifier
{
    private readonly ExternalAuthOptions _options;
    private readonly ILogger<GoogleTokenVerifier> _logger;
    private readonly Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>> _validateAsync;

    public GoogleTokenVerifier(
        IOptions<ExternalAuthOptions> options,
        ILogger<GoogleTokenVerifier> logger,
        Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>>? validateAsync = null)
    {
        _options = options.Value;
        _logger = logger;
        _validateAsync = validateAsync ?? GoogleJsonWebSignature.ValidateAsync;
    }

    public bool IsConfigured => _options.Google.IsConfigured;

    public string? ClientId => IsConfigured ? _options.Google.ClientId.Trim() : null;

    public async Task<GoogleUserIdentity> VerifyAsync(string idToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConfigured)
        {
            throw new BadRequestException("Google sign-in is not configured on this server.");
        }

        if (string.IsNullOrWhiteSpace(idToken))
        {
            throw new UnauthorizedException("Google ID token is required.");
        }

        var settings = new GoogleJsonWebSignature.ValidationSettings
        {
            Audience = [ClientId!]
        };

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await _validateAsync(idToken.Trim(), settings);
        }
        catch (InvalidJwtException ex)
        {
            // Never log raw ID tokens.
            _logger.LogWarning("Google ID token validation failed: {Reason}", ex.Message);
            throw new UnauthorizedException("Google sign-in token is invalid or has expired. Please try again.");
        }

        if (string.IsNullOrWhiteSpace(payload.Subject) || string.IsNullOrWhiteSpace(payload.Email))
        {
            _logger.LogWarning("Google ID token missing required subject or email claims.");
            throw new UnauthorizedException("Google did not return a valid account identifier and email.");
        }

        if (!payload.EmailVerified)
        {
            throw new UnauthorizedException(
                "Google has not verified the email address on this account, so TutorHub cannot sign you in.");
        }

        return new GoogleUserIdentity(
            Subject: payload.Subject.Trim(),
            Email: payload.Email.Trim().ToLowerInvariant(),
            EmailVerified: payload.EmailVerified,
            FullName: payload.Name?.Trim(),
            AvatarUrl: payload.Picture?.Trim());
    }
}
