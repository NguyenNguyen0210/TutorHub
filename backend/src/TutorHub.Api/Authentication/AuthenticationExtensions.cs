using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Authentication.Jwt;

namespace TutorHub.Api.Authentication;

internal static class AuthenticationExtensions
{
    internal static void AddPresentationAuthentication(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                // HTTPS metadata only skippable in Development (local HTTP).
                options.RequireHttpsMetadata = !environment.IsDevelopment();
                options.SaveToken = true;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        if (!Guid.TryParse(context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
                        {
                            context.Fail("Access token is missing a valid user ID.");
                            return;
                        }

                        // Verify account status once at SignalR handshake/negotiate (HTTP API remains stateless).
                        if (context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        {
                            var db = context.HttpContext.RequestServices.GetRequiredService<IAppDbContext>();
                            var isActive = await db.Users.AsNoTracking().AnyAsync(
                                u => u.Id == userId && u.Status == AccountStatus.Active,
                                context.HttpContext.RequestAborted);
                            if (!isActive)
                            {
                                context.Fail("Account is not active.");
                                return;
                            }
                        }

                        // Populate ExpiresUtc so SignalR's CloseOnAuthenticationExpiration closes expired JWT connections.
                        if (context.SecurityToken.ValidTo != DateTime.MinValue)
                        {
                            context.Properties.ExpiresUtc = new DateTimeOffset(
                                DateTime.SpecifyKind(context.SecurityToken.ValidTo, DateTimeKind.Utc));
                        }
                    },
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                        {
                            context.Token = accessToken;
                        }
                        return Task.CompletedTask;
                    }
                };
            });

        services.AddAuthorization();
    }
}
