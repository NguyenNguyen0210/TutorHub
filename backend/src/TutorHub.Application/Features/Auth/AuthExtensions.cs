using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Auth;

internal static class AuthUseCasesServiceCollectionExtensions
{
    internal static void AddAuthUseCases(this IServiceCollection services)
    {
        services.AddOptions<AuthTokenLifetimeOptions>()
            .BindConfiguration(AuthTokenLifetimeOptions.SectionName)
            .ValidateOnStart();

        services.AddOptions<AuthLockoutOptions>()
            .BindConfiguration(AuthLockoutOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // External sign-in is optional. Missing provider credentials keep it disabled.
        services.AddOptions<ExternalAuthOptions>()
            .BindConfiguration(ExternalAuthOptions.SectionName);

        services.AddScoped<AuthSessionService>();
    }
}
