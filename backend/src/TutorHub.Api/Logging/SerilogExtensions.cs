using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Sinks.SystemConsole.Themes;

namespace TutorHub.Api.Logging;

internal static class SerilogExtensions
{
    internal static void AddPresentationLogging(this WebApplicationBuilder builder)
    {
        // Structured logging to console, with compact JSON in production.
        // Levels/enrichment come from the Serilog config section first; the code
        // below sets safe defaults and environment-specific console formatting.
        builder.Services.AddSerilog((services, loggerConfig) =>
        {
            loggerConfig
                .ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithEnvironmentName()
                .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                .MinimumLevel.Override("System", LogEventLevel.Warning);

            // Console sink: Human-readable ANSI colored in Development, Compact JSON in Production/Containers
            if (builder.Environment.IsDevelopment())
            {
                loggerConfig.WriteTo.Console(
                    theme: AnsiConsoleTheme.Code,
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}");
            }
            else
            {
                loggerConfig.WriteTo.Console(new RenderedCompactJsonFormatter());
            }
        });
    }
}
