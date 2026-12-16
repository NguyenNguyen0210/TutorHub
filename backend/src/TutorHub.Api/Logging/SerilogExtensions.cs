using Serilog;
using Serilog.Events;

namespace TutorHub.Api.Logging;

internal static class SerilogExtensions
{
    internal static void AddPresentationLogging(this WebApplicationBuilder builder)
    {
        builder.Services.AddHostedService<StartupSummary>();
        builder.Services.AddSerilog((services, loggerConfig) =>
        {
            var config = builder.Configuration;
            var dev = builder.Environment.IsDevelopment();
            loggerConfig
                .ReadFrom.Configuration(config)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
                .Enrich.WithProperty("EnvironmentName", builder.Environment.EnvironmentName)
                // Program logs the final startup exception with safe configuration keys.
                .Filter.ByExcluding(e => e.Exception is not null &&
                    e.Properties.TryGetValue("SourceContext", out var source) &&
                    source is ScalarValue { Value: "Microsoft.Extensions.Hosting.Internal.Host" } &&
                    e.MessageTemplate.Text == "Hosting failed to start")
                .Filter.ByExcluding(new WorkerDatabaseLogFilter(TimeProvider.System).IsRepeated)
                .WriteTo.Console(new ConsoleLogFormatter(config, dev));

            if (Enum.TryParse<LogEventLevel>(config["Logging:MinimumLevel"], true, out var level)
                && Enum.IsDefined(level))
            {
                loggerConfig.MinimumLevel.Is(level).MinimumLevel.Override("TutorHub", level);
            }
        });
    }
}
