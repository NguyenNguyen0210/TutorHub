using DotNetEnv;
using Serilog;
using TutorHub.Api;
using TutorHub.Api.Logging;
using TutorHub.Application;
using TutorHub.Infrastructure;
using TutorHub.Infrastructure.Persistence;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(new ConsoleLogFormatter(new ConfigurationBuilder().AddEnvironmentVariables().Build(),
        string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development",
            StringComparison.OrdinalIgnoreCase)))
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting TutorHub API");

    var builder = WebApplication.CreateBuilder(args);

    if (builder.Environment.IsDevelopment())
    {
        Env.NoClobber().TraversePath().Load();
    }

    builder.Configuration.AddEnvironmentVariables();
    builder.AddPresentation();
    builder.Services.AddApplication();
    builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);

    var app = builder.Build();

    await app.Services.MigrateDatabaseOnStartupAsync(app.Configuration);
    app.UsePresentation();

    app.Run();
}
catch (HostAbortedException)
{
    // Thrown intentionally by EF Core design-time tooling (dotnet ef); do not treat as fatal.
}
catch (Exception ex)
{
    Log.Fatal(ex, "TutorHub API terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program { }
