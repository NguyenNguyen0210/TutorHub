using FluentAssertions;
using Google.Apis.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Options;
using TutorHub.Infrastructure.Authentication.External;

namespace TutorHub.Infrastructure.UnitTests.Authentication;

public class GoogleTokenVerifierTests
{
    private static ExternalAuthOptions ConfiguredOptions(string clientId = "test-client-id.apps.googleusercontent.com") =>
        new() { Google = new GoogleAuthOptions { ClientId = clientId } };

    [Fact]
    public async Task VerifyAsync_WhenClientIdMissing_ReportsDisabledAndThrowsBadRequest()
    {
        var verifier = new GoogleTokenVerifier(
            Options.Create(new ExternalAuthOptions()),
            Mock.Of<ILogger<GoogleTokenVerifier>>());

        verifier.IsConfigured.Should().BeFalse();
        verifier.ClientId.Should().BeNull();

        var act = () => verifier.VerifyAsync("some-token");
        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task VerifyAsync_PassesConfiguredAudienceAndReturnsNormalizedIdentity()
    {
        GoogleJsonWebSignature.ValidationSettings? capturedSettings = null;
        var verifier = new GoogleTokenVerifier(
            Options.Create(ConfiguredOptions("my-client-id.apps.googleusercontent.com")),
            Mock.Of<ILogger<GoogleTokenVerifier>>(),
            validateAsync: (_, settings) =>
            {
                capturedSettings = settings;
                return Task.FromResult(new GoogleJsonWebSignature.Payload
                {
                    Subject = "google-sub-123",
                    Email = "  User@Example.COM ",
                    EmailVerified = true,
                    Name = "Nguyen Van A",
                    Picture = "https://lh3.googleusercontent.com/avatar"
                });
            });

        var identity = await verifier.VerifyAsync("valid-id-token");

        capturedSettings.Should().NotBeNull();
        capturedSettings!.Audience.Should().ContainSingle().Which.Should().Be("my-client-id.apps.googleusercontent.com");
        identity.Subject.Should().Be("google-sub-123");
        identity.Email.Should().Be("user@example.com");
        identity.EmailVerified.Should().BeTrue();
        identity.FullName.Should().Be("Nguyen Van A");
        identity.AvatarUrl.Should().Be("https://lh3.googleusercontent.com/avatar");
    }

    [Fact]
    public async Task VerifyAsync_WhenInvalidOrExpiredJwt_ThrowsUnauthorizedAndNeverLogsRawToken()
    {
        const string secretRawToken = "eyJhbGciOiJSUzI1NiJ9.super-secret-raw-id-token.sig";
        var logger = new Mock<ILogger<GoogleTokenVerifier>>();

        var verifier = new GoogleTokenVerifier(
            Options.Create(ConfiguredOptions()),
            logger.Object,
            validateAsync: (_, _) => throw new InvalidJwtException("JWT has expired."));

        var act = () => verifier.VerifyAsync(secretRawToken);
        await act.Should().ThrowAsync<UnauthorizedException>();

        logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Should()
            .NotContain(i => i.Arguments[2].ToString()!.Contains(secretRawToken, StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyAsync_WhenEmailNotVerified_ThrowsUnauthorized()
    {
        var verifier = new GoogleTokenVerifier(
            Options.Create(ConfiguredOptions()),
            Mock.Of<ILogger<GoogleTokenVerifier>>(),
            validateAsync: (_, _) => Task.FromResult(new GoogleJsonWebSignature.Payload
            {
                Subject = "sub-1",
                Email = "unverified@example.com",
                EmailVerified = false
            }));

        var act = () => verifier.VerifyAsync("token");
        await act.Should().ThrowAsync<UnauthorizedException>();
    }

    [Fact]
    public async Task VerifyAsync_WhenSubjectMissing_ThrowsUnauthorized()
    {
        var verifier = new GoogleTokenVerifier(
            Options.Create(ConfiguredOptions()),
            Mock.Of<ILogger<GoogleTokenVerifier>>(),
            validateAsync: (_, _) => Task.FromResult(new GoogleJsonWebSignature.Payload
            {
                Subject = "",
                Email = "user@example.com",
                EmailVerified = true
            }));

        var act = () => verifier.VerifyAsync("token");
        await act.Should().ThrowAsync<UnauthorizedException>();
    }
}
