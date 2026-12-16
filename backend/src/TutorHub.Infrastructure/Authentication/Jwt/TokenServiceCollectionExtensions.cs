using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Authentication.Passwords;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Infrastructure.Authentication.Jwt;

internal static class TokenServiceCollectionExtensions
{
    internal static void AddTokenServices(this IServiceCollection services)
    {
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RefreshTokenOptions>()
            .BindConfiguration(RefreshTokenOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordResetOptions>()
            .BindConfiguration(PasswordResetOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IJwtService, JwtService>();
        services.AddSingleton<IRefreshTokenHasher, RefreshTokenHasher>();
    }
}
