using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TutorHub.Application.Abstractions.Email;

namespace TutorHub.Infrastructure.Email;

internal static class EmailSenderServiceCollectionExtensions
{
    internal static void AddEmailSender(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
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
