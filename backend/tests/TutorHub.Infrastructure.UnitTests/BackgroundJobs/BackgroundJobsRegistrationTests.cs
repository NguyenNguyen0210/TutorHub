using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using TutorHub.Infrastructure.BackgroundJobs;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Idempotency;
using TutorHub.Infrastructure.Messaging.Outbox;

namespace TutorHub.Infrastructure.UnitTests.BackgroundJobs;

/// <summary>
/// All five background jobs must be registered, including when a legacy flag is supplied.
/// </summary>
public class BackgroundJobsRegistrationTests
{
    private static readonly Type[] JobTypes =
    [
        typeof(BookingTimeoutBackgroundService),
        typeof(OutboxDispatcherJob),
        typeof(EmailDeliveryJob),
        typeof(AutoPayoutJob),
        typeof(IdempotencyCleanupJob),
        typeof(RefreshTokenCleanupJob),
    ];

    private static ServiceCollection BuildServices(string? flagValue)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] =
                "Host=localhost;Port=5432;Database=tutorhub;Username=tutorhub;Password=123456",
        };

        if (flagValue is not null)
        {
            settings["BackgroundJobs:Enabled"] = flagValue;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        // A real host registers IConfiguration in the container; BindConfiguration relies on it.
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration, new StubHostEnvironment());

        return services;
    }

    private static IEnumerable<Type?> RegisteredJobImplementations(ServiceCollection services)
        => services
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType)
            .Where(type => type?.Assembly == typeof(BookingTimeoutBackgroundService).Assembly);

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData("false")]
    public void RegistersAllFiveJobsRegardlessOfLegacyFlag(string? flagValue)
    {
        var services = BuildServices(flagValue);

        RegisteredJobImplementations(services).Should().BeEquivalentTo(JobTypes);
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "TutorHub.Infrastructure.UnitTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
