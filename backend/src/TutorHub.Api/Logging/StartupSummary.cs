using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.Logging;

// Observational only. Never delay readiness or apply migrations from the logging path.
internal sealed class StartupSummary(
    IServiceScopeFactory scopes, HealthCheckService checks, IHostApplicationLifetime lifetime,
    IHostEnvironment environment, IConfiguration configuration, ILogger<StartupSummary> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        try
        {
            await started.Task.WaitAsync(stoppingToken);
            logger.LogInformation("Host started in {EnvironmentName} on .NET {Runtime} | MigrateOnStartup={AutoMigration}",
                environment.EnvironmentName, Environment.Version.ToString(), configuration.GetValue<bool>("Database:MigrateOnStartup"));
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var report = await checks.CheckHealthAsync(r => r.Name is "database" or "redis", timeout.Token);
            foreach (var (name, entry) in report.Entries)
            {
                logger.Log(entry.Status == HealthStatus.Healthy ? LogLevel.Information : LogLevel.Warning,
                    "{Dependency} status={HealthStatus}", name, entry.Status.ToString());
            }

            if (!report.Entries.TryGetValue("database", out var database) || database.Status != HealthStatus.Healthy)
                return;

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;
            var applied = (await db.GetAppliedMigrationsAsync(timeout.Token)).ToHashSet();
            var pending = db.GetMigrations().Except(applied).ToArray();
            logger.Log(pending.Length == 0 ? LogLevel.Information : LogLevel.Warning,
                "Migrations applied={Applied} pending={Pending} next={NextMigration}",
                applied.Count, pending.Length, pending.FirstOrDefault() ?? "none");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Startup diagnostics incomplete");
        }
    }
}
