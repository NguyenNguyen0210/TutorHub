using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Full app with console logging. Redis remains registered, but
/// <c>/health/live</c> runs zero health checks, so no Postgres, Redis, or
/// Docker is needed. Background jobs are removed for determinism, like the
/// shared integration factory.
/// </summary>
public sealed class ApiBootFactory : WebApplicationFactory<Program>
{
    public const string AllowedOrigin = "https://cors.tutorhub.test";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins"] = AllowedOrigin,
                ["Database:MigrateOnStartup"] = "false",
                // Test-only values required by ValidateOnStart.
                ["Jwt:Secret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["RefreshToken:Pepper"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["PasswordReset:HmacSecret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["VnPay:TmnCode"] = "TESTTMN1",
                ["VnPay:HashSecret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["ObjectStorage:BucketName"] = "tutorhub-test",
                ["ObjectStorage:Region"] = "ap-southeast-1",
                ["ObjectStorage:AccessKeyId"] = "test-access-key-id",
                ["ObjectStorage:SecretAccessKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
            });
        });

        builder.ConfigureServices(services =>
        {
            var hosted = services
                .Where(d => d.ServiceType == typeof(IHostedService))
                .ToList();
            foreach (var descriptor in hosted)
            {
                services.Remove(descriptor);
            }
        });
    }
}
