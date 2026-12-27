using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Entities;
using TutorHub.Infrastructure.Authentication.Passwords;
using TutorHub.Infrastructure.BackgroundJobs;
using TutorHub.Infrastructure.Idempotency;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.UnitTests.Redis;

public class RedisCoordinationTests
{
    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "TutorHub.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration BuildMinimalConfig(string? connectionStringsRedis = null, string? redisSectionConn = null, string? instanceName = null)
    {
        var dict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Port=5433;Database=tutorhub;Username=tutorhub;Password=123456",
            ["Jwt:Secret"] = "12345678901234567890123456789012",
            ["RefreshToken:Pepper"] = "12345678901234567890123456789012",
            ["PasswordReset:HmacSecret"] = "12345678901234567890123456789012",
            ["VnPay:TmnCode"] = "TEST",
            ["VnPay:HashSecret"] = "12345678901234567890123456789012",
            ["VnPay:ReturnUrl"] = "http://localhost:5173/payment/return",
            ["Email:SiteUrl"] = "http://localhost:5173",
            ["ObjectStorage:ServiceUrl"] = "https://storage.unit.test",
            ["ObjectStorage:BucketName"] = "test-bucket",
            ["ObjectStorage:AccessKeyId"] = "test",
            ["ObjectStorage:SecretAccessKey"] = "test",
            ["Smtp:Host"] = "smtp.resend.com",
            ["Smtp:Port"] = "587",
            ["Smtp:FromAddress"] = "noreply@test.local",
            ["Smtp:FromDisplayName"] = "TutorHub",
            ["Smtp:UserName"] = "resend",
            ["Smtp:Password"] = "re_test_key"
        };

        if (connectionStringsRedis is not null) dict["ConnectionStrings:Redis"] = connectionStringsRedis;
        if (redisSectionConn is not null) dict["Redis:ConnectionString"] = redisSectionConn;
        if (instanceName is not null) dict["Redis:InstanceName"] = instanceName;

        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    [Fact]
    public void AddInfrastructure_ProductionWithoutRedis_ThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();
        var config = BuildMinimalConfig();

        var act = () => services.AddInfrastructure(config, new TestHostEnvironment(Environments.Production));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Redis*");
    }

    [Fact]
    public void AddInfrastructure_StagingWithoutRedis_ThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();
        var config = BuildMinimalConfig();

        var act = () => services.AddInfrastructure(config, new TestHostEnvironment(Environments.Staging));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Redis*");
    }

    [Fact]
    public void AddInfrastructure_DevelopmentWithoutRedis_FallsBackToLocalhost()
    {
        var services = new ServiceCollection();
        var config = BuildMinimalConfig(instanceName: "tutorhub:dev:");

        services.AddInfrastructure(config, new TestHostEnvironment(Environments.Development));
        using var provider = services.BuildServiceProvider();

        var opts = provider.GetRequiredService<IOptions<RedisOptions>>().Value;
        opts.ConnectionString.Should().Be("localhost:6379");
        opts.NormalizedInstancePrefix.Should().Be("tutorhub:dev:");
    }

    [Fact]
    public async Task PasswordResetOtpStore_UsesConfiguredInstancePrefixInRedisKeys()
    {
        RedisKey capturedKey = default;
        var db = new Mock<IDatabase>();
        db.Setup(d => d.StringSetAsync(
                It.IsAny<RedisKey>(),
                It.IsAny<RedisValue>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<bool>(),
                It.IsAny<When>(),
                It.IsAny<CommandFlags>()))
            .Callback<RedisKey, RedisValue, TimeSpan?, bool, When, CommandFlags>((k, _, _, _, _, _) => capturedKey = k)
            .ReturnsAsync(true);

        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);

        var store = new PasswordResetOtpStore(
            Options.Create(new PasswordResetOptions { HmacSecret = "12345678901234567890123456789012" }),
            multiplexer.Object,
            Options.Create(new RedisOptions { ConnectionString = "localhost:6379", InstanceName = "tutorhub:prod" }));

        await store.SetOtpAsync("Student@Example.com", "123456", TimeSpan.FromMinutes(5));

        capturedKey.ToString().Should().Be("tutorhub:prod:auth:otp:forgot-password:student@example.com");
    }

    [Fact]
    public async Task CleanupJobs_WhenStoppingTokenCancelled_StopGracefullyWithoutThrowing()
    {
        var db = new Mock<IAppDbContext>();
        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(DateTime.UtcNow);

        var sp = new Mock<IServiceProvider>();
        sp.Setup(p => p.GetService(typeof(IAppDbContext))).Returns(db.Object);
        sp.Setup(p => p.GetService(typeof(IClock))).Returns(clock.Object);

        var scope = new Mock<IServiceScope>();
        scope.SetupGet(s => s.ServiceProvider).Returns(sp.Object);
        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var refreshJob = new RefreshTokenCleanupJob(scopeFactory.Object, NullLogger<RefreshTokenCleanupJob>.Instance);
        var idempotencyJob = new IdempotencyCleanupJob(scopeFactory.Object, NullLogger<IdempotencyCleanupJob>.Instance);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await refreshJob.StartAsync(cts.Token);
        await idempotencyJob.StartAsync(cts.Token);
        await refreshJob.StopAsync(CancellationToken.None);
        await idempotencyJob.StopAsync(CancellationToken.None);
    }
}
