using TutorHub.Application.Abstractions.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Integration harness against the developer's local Postgres container
/// (no Testcontainers by owner decision). Uses a dedicated database so the
/// dev seed data stays untouched. Background jobs are removed: tests assert
/// synchronously committed state, and jobs would otherwise race them.
/// </summary>
public class IntegrationWebApplicationFactory : WebApplicationFactory<Program>
{
    private static readonly string LocalDatabaseConnectionString = GetLocalDatabaseConnectionString();
    private static readonly string DatabaseName = GetTestDatabaseName();

    public static readonly string IntegrationConnectionString =
        WithDatabase(DatabaseName);

    private static string GetLocalDatabaseConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (directory is not null)
            {
                var dotenv = Path.Combine(directory.FullName, ".env");
                if (File.Exists(dotenv))
                {
                    connectionString = File.ReadLines(dotenv)
                        .Select(line => line.Trim())
                        .Where(line => line.StartsWith("ConnectionStrings__DefaultConnection=", StringComparison.Ordinal))
                        .Select(line => line.Split('=', 2)[1].Trim().Trim('"', '\''))
                        .FirstOrDefault();
                    break;
                }

                directory = directory.Parent;
            }
        }

        // CI provisions PostgreSQL separately, so support its existing test-only variables.
        connectionString ??= $"Host=localhost;Port={Environment.GetEnvironmentVariable("POSTGRES_PORT") ?? "5433"};" +
            $"Database=postgres;Username=tutorhub;Password={Environment.GetEnvironmentVariable("POSTGRES_PASSWORD") ?? "123456"}";

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.Host is not ("localhost" or "127.0.0.1" or "::1"))
        {
            throw new InvalidOperationException("Integration tests require local PostgreSQL; refusing to use a remote database.");
        }

        return builder.ConnectionString;
    }

    private static string WithDatabase(string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(LocalDatabaseConnectionString)
        {
            Database = database
        };
        return builder.ConnectionString;
    }

    private static string GetTestDatabaseName()
    {
        var name = Environment.GetEnvironmentVariable("POSTGRES_TEST_DATABASE") ?? "tutorhub_integration";
        if (!Regex.IsMatch(name, @"^tutorhub_integration(?:_[a-z0-9_]+)?$", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("POSTGRES_TEST_DATABASE must start with tutorhub_integration and contain only lowercase letters, digits, or underscores.");
        }
        return name;
    }

    private static readonly object Sync = new();
    private static bool _initialized;

    /// <summary>
    /// Shared ambient current-user. Singleton so tests can set the acting user
    /// before dispatch; replaces the real HTTP-context-based implementation.
    /// </summary>
    public TestCurrentUserService CurrentUser { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = IntegrationConnectionString,
                ["ConnectionStrings:Redis"] = Environment.GetEnvironmentVariable("ConnectionStrings__Redis") ?? "localhost:6379",
                ["Redis:InstanceName"] = $"tutorhub-it-{Guid.NewGuid():N}:",
                ["Cors:AllowedOrigins"] = "http://localhost:5173",
                ["PlatformFee:Rate"] = "0.10",
                ["Jwt:Secret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["RefreshToken:Pepper"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["PasswordReset:HmacSecret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["VnPay:TmnCode"] = "TESTTMN",
                ["VnPay:HashSecret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["VnPay:ReturnUrl"] = "http://localhost:5173/payment/return",
                ["Email:SiteUrl"] = "http://localhost:5173",
                ["CloudflareR2:AccountId"] = "integration-test",
                ["CloudflareR2:BucketName"] = "integration-test",
                ["CloudflareR2:AccessKeyId"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                ["CloudflareR2:SecretAccessKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
            });
        });

        builder.ConfigureServices(services =>
        {
            // Remove all background workers: deterministic tests only.
            var hosted = services
                .Where(d => d.ServiceType == typeof(IHostedService))
                .ToList();
            foreach (var descriptor in hosted)
            {
                services.Remove(descriptor);
            }

            // Use scoped ICurrentUserService so concurrent tasks/JWTs never share a mutable actor.
            var currentUserDescriptors = services
                .Where(d => d.ServiceType == typeof(TutorHub.Application.Abstractions.Authentication.ICurrentUserService))
                .ToList();
            foreach (var descriptor in currentUserDescriptors)
            {
                services.Remove(descriptor);
            }

            services.AddScoped<TestCurrentUserService>();
            services.AddScoped<TutorHub.Application.Abstractions.Authentication.ICurrentUserService>(sp =>
                new ScopedTestCurrentUserService(
                    sp.GetRequiredService<TestCurrentUserService>(),
                    sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>(),
                    CurrentUser));

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<RecordingEmailSender>();
            services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<RecordingEmailSender>());

            services.RemoveAll<IObjectStorageService>();
            services.AddSingleton<IObjectStorageService, TestObjectStorageService>();
        });
    }

    /// <summary>
    /// Recreates the dedicated integration database and applies all migrations.
    /// The strict name allow-list makes the destructive reset impossible to run
    /// against the development or production database. Runs once per test process.
    /// </summary>
    public static void EnsureDatabase()
    {
        lock (Sync)
        {
            if (_initialized)
            {
                return;
            }

            var maintenanceCs = WithDatabase("postgres");
            NpgsqlConnection.ClearAllPools();
            using (var conn = new NpgsqlConnection(maintenanceCs))
            {
                conn.Open();
                using var reset = conn.CreateCommand();
                reset.CommandText = $"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE); CREATE DATABASE \"{DatabaseName}\"";
                reset.ExecuteNonQuery();
            }

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(
                    IntegrationConnectionString,
                    npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
                .Options;

            using (var context = new AppDbContext(options))
            {
                context.Database.Migrate();
            }

            _initialized = true;
        }
    }
}
