using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.GoogleLogin;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.Features.Auth.RefreshToken;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class GoogleLoginIntegrationTests : IntegrationTestBase
{
    private sealed class FakeGoogleTokenVerifier : IGoogleTokenVerifier
    {
        public Task<GoogleUserIdentity> VerifyAsync(string idToken, CancellationToken cancellationToken = default)
        {
            // Convention: "valid:<sub_id>:<email>[:unverified]"
            if (idToken.StartsWith("valid:", StringComparison.Ordinal))
            {
                var parts = idToken.Split(':');
                var verified = parts.Length < 4 || parts[3] != "unverified";
                if (!verified)
                {
                    throw new UnauthorizedException(
                        "Google has not verified the email address on this account, so TutorHub cannot sign you in.");
                }

                return Task.FromResult(new GoogleUserIdentity(
                    Subject: parts[1].Trim(),
                    Email: parts[2].Trim().ToLowerInvariant(),
                    FullName: "Google Integration User",
                    AvatarUrl: "https://example.com/avatar.png"));
            }

            throw new UnauthorizedException("Google sign-in token is invalid or has expired. Please try again.");
        }
    }

    public GoogleLoginIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task FirstTimeGoogleLogin_ConcurrentRequests_EnforceSingleUserAndExternalLogin()
    {
        using var testFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGoogleTokenVerifier>();
                services.AddSingleton<IGoogleTokenVerifier, FakeGoogleTokenVerifier>();
            });
        });

        var suffix = Guid.NewGuid().ToString("N");
        var sub = $"sub-race-{suffix}";
        var email = $"google_race_{suffix}@example.com";
        var idToken = $"valid:{sub}:{email}";

        async Task<bool> TryGoogleLoginAsync()
        {
            using var scope = testFactory.Services.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();
            try
            {
                await sender.Send(new GoogleLoginCommand(idToken, "Student"));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(TryGoogleLoginAsync(), TryGoogleLoginAsync(), TryGoogleLoginAsync());
        results.Count(ok => ok).Should().Be(1);
        results.Count(ok => !ok).Should().Be(2);

        (await Db.Users.AsNoTracking().CountAsync(u => u.Email == email)).Should().Be(1);
        (await Db.ExternalLogins.AsNoTracking().CountAsync(l => l.Provider == ExternalAuthProvider.Google && l.ProviderUserId == sub)).Should().Be(1);
    }

    [Fact]
    public async Task GoogleRegistrationAsTutor_CanSubmitTutorApplication()
    {
        using var testFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGoogleTokenVerifier>();
                services.AddSingleton<IGoogleTokenVerifier, FakeGoogleTokenVerifier>();
            });
        });

        var suffix = Guid.NewGuid().ToString("N");
        var email = $"google_tutor_{suffix}@example.com";
        var idToken = $"valid:sub-tutor-{suffix}:{email}";

        using var scope = testFactory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();
        var auth = await sender.Send(new GoogleLoginCommand(idToken, "Tutor"));

        auth.User.Role.Should().Be("Tutor");
        SetCurrentUser(auth.User.Id, UserRole.Tutor);

        var application = await SendAsync(new SubmitTutorApplicationCommand(
            Bio: "Math tutor registered via Google.",
            Education: "B.Sc. Mathematics",
            ExperienceYears: 3));

        application.Status.Should().Be(TutorApplicationStatus.Pending.ToString());
    }

    [Fact]
    public async Task FirstTimeGoogleLogin_WithoutRole_ReturnsRegistrationRequired_AndAllowsChoosingTutor()
    {
        using var testFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGoogleTokenVerifier>();
                services.AddSingleton<IGoogleTokenVerifier, FakeGoogleTokenVerifier>();
            });
        });

        var suffix = Guid.NewGuid().ToString("N");
        var email = $"google_choose_role_{suffix}@example.com";
        var idToken = $"valid:sub-choose-{suffix}:{email}";

        using var scope = testFactory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();

        var firstAttempt = () => sender.Send(new GoogleLoginCommand(idToken));
        var conflict = await firstAttempt.Should().ThrowAsync<ConflictException>();
        conflict.Which.Errors.Should().ContainMatch($"*{GoogleLoginCommandHandler.RegistrationRequiredCode}*");
        (await Db.Users.AsNoTracking().AnyAsync(u => u.Email == email)).Should().BeFalse();

        var registered = await sender.Send(new GoogleLoginCommand(idToken, "Tutor"));
        registered.User.Role.Should().Be("Tutor");
        (await Db.Users.AsNoTracking().CountAsync(u => u.Email == email)).Should().Be(1);
    }

    [Fact]
    public async Task LocalAccountCollision_RequiresPasswordLink_AndPreservesPasswordLoginAndRefreshToken()
    {
        using var testFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IGoogleTokenVerifier>();
                services.AddSingleton<IGoogleTokenVerifier, FakeGoogleTokenVerifier>();
            });
        });

        var suffix = Guid.NewGuid().ToString("N");
        var email = $"local_link_{suffix}@example.com";
        const string localPassword = "LocalPassword123!";
        var idToken = $"valid:sub-link-{suffix}:{email}";

        // 1. Register a local account
        await SendAsync(new RegisterCommand(email, localPassword, "Local Student", null, UserRole.Student));

        using var scope = testFactory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();

        // 2. Google login must NOT auto-link; returns 409 ACCOUNT_LINK_REQUIRED
        var autoLinkAttempt = () => sender.Send(new GoogleLoginCommand(idToken));
        var conflict = await autoLinkAttempt.Should().ThrowAsync<ConflictException>();
        conflict.Which.Errors.Should().ContainMatch($"*{GoogleLoginCommandHandler.AccountLinkRequiredCode}*");

        // 3. Wrong password cannot link
        var wrongPassAttempt = () => sender.Send(new LinkGoogleAccountCommand(idToken, "WrongPassword!"));
        await wrongPassAttempt.Should().ThrowAsync<UnauthorizedException>();

        // 4. Correct password links Google and issues tokens
        var linked = await sender.Send(new LinkGoogleAccountCommand(idToken, localPassword));
        linked.AccessToken.Should().NotBeNullOrWhiteSpace();
        linked.RefreshToken.Should().NotBeNullOrWhiteSpace();

        // 5. Subsequent Google login succeeds directly by sub
        var secondGoogle = await sender.Send(new GoogleLoginCommand(idToken));
        secondGoogle.User.Id.Should().Be(linked.User.Id);

        // 6. Regression: original local Password Login still works (password untouched)
        var passwordLogin = await SendAsync(new LoginCommand(email, localPassword));
        passwordLogin.User.Id.Should().Be(linked.User.Id);

        // 7. Regression: Refresh Token rotation still works cleanly
        var rotated = await SendAsync(new RefreshTokenCommand(passwordLogin.RefreshToken));
        rotated.AccessToken.Should().NotBeNullOrWhiteSpace();
        rotated.RefreshToken.Should().NotBe(passwordLogin.RefreshToken);
    }

    [Fact]
    public async Task GoogleLogin_WhenClientIdNotConfigured_ReturnsBadRequest()
    {
        using var disabledFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ExternalAuth:Google:ClientId"] = ""
                });
            });
        });

        using var disabledClient = disabledFactory.CreateClient();

        // Calling POST /api/v1/auth/google when disabled returns 400 Bad Request
        var disabledLogin = await disabledClient.PostAsJsonAsync("/api/v1/auth/google", new { idToken = "any-token" });
        disabledLogin.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
