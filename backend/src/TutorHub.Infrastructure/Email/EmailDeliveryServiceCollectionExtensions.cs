using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.Storage.CloudflareR2;

namespace TutorHub.Infrastructure.Email;

internal static class EmailDeliveryServiceCollectionExtensions
{
    internal static void AddEmailDelivery(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // Email delivery via MailKit (SMTP). A deployment opts in by configuring
        // Smtp:Host and Smtp:FromAddress; Development may run without one (log-only fallback),
        // but anywhere else a missing SMTP configuration is a startup failure rather than
        // silently dropping notification emails.
        if (!string.IsNullOrWhiteSpace(configuration["Smtp:Host"]) &&
            !string.IsNullOrWhiteSpace(configuration["Smtp:FromAddress"]))
        {
            services.AddOptions<SmtpOptions>()
                .BindConfiguration(SmtpOptions.SectionName)
                .ValidateDataAnnotations()
                .ValidateOnStart();

            services.AddScoped<IEmailSender, MailKitEmailSender>();
        }
        else if (environment.IsDevelopment())
        {
            services.AddScoped<IEmailSender, LogOnlyEmailSender>();
        }
        else
        {
            throw new InvalidOperationException(
                "Smtp:Host and Smtp:FromAddress must be configured outside Development: notification email is a " +
                "product requirement, and a log-only sender would drop it without a trace.");
        }
    }
}
