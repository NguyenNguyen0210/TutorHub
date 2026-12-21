using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Options;
using Xunit;

namespace TutorHub.Application.UnitTests.Options;

public class ApplicationServiceCollectionExtensionsTests
{
    private static Dictionary<string, string?> ValidConfig() => new()
    {
        ["PlatformFee:Rate"] = "0.10",
        ["Scheduling:MinimumNoticeHours"] = "2",
        ["Withdrawal:MinAmount"] = "50000",
        ["Email:SiteUrl"] = "https://tutorhub.local",
        ["Review:WindowDays"] = "14",
        ["BankTransfer:BankName"] = "Vietcombank",
        ["BankTransfer:AccountNumber"] = "1234567890",
        ["BankTransfer:AccountName"] = "TUTORHUB"
    };

    private static ServiceCollection BuildServices(Dictionary<string, string?> configValues)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddSingleton(Mock.Of<IAppDbContext>());
        services.AddSingleton<IClock>(StubClock.Instance);
        services.AddSingleton<ITransactionLock>(NoOpTransactionLock.Instance);
        services.AddSingleton(Mock.Of<IAuditLogService>());
        services.AddSingleton(Mock.Of<ICurrentUserService>());
        services.AddSingleton(Mock.Of<IEmailSender>());
        services.AddSingleton(Mock.Of<IRealtimeNotifier>());
        services.AddApplication();
        return services;
    }

    [Fact]
    public void AddApplication_RegistersExpectedLifetimesAndResolvesServicesAndOptions()
    {
        var services = BuildServices(ValidConfig());

        services.Should().Contain(d =>
            d.ServiceType == typeof(SessionSchedulePolicy) &&
            d.ImplementationType == typeof(SessionSchedulePolicy) &&
            d.Lifetime == ServiceLifetime.Transient);
        services.Should().Contain(d =>
            d.ServiceType == typeof(IEnrollmentActivationService) &&
            d.ImplementationType == typeof(EnrollmentActivationService) &&
            d.Lifetime == ServiceLifetime.Scoped);
        services.Should().Contain(d =>
            d.ServiceType == typeof(IEnrollmentCancellationService) &&
            d.ImplementationType == typeof(EnrollmentCancellationService) &&
            d.Lifetime == ServiceLifetime.Scoped);
        services.Should().Contain(d =>
            d.ServiceType == typeof(IStudentWalletService) &&
            d.ImplementationType == typeof(StudentWalletService) &&
            d.Lifetime == ServiceLifetime.Scoped);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<SessionSchedulePolicy>().Should().NotBeNull();
        sp.GetRequiredService<IEnrollmentActivationService>().Should().BeOfType<EnrollmentActivationService>();
        sp.GetRequiredService<IEnrollmentCancellationService>().Should().BeOfType<EnrollmentCancellationService>();
        sp.GetRequiredService<IOptions<PlatformFeeOptions>>().Value.Rate.Should().Be(0.10m);
        sp.GetRequiredService<IOptions<SchedulingOptions>>().Value.MinimumNoticeHours.Should().Be(2);
        sp.GetRequiredService<IOptions<WithdrawalOptions>>().Value.MinAmount.Should().Be(50_000m);
        sp.GetRequiredService<IOptions<EmailOptions>>().Value.NormalizedSiteUrl.Should().Be("https://tutorhub.local");
    }

    [Fact]
    public void AddApplication_PreservesLegacyCompatibilityKeysForReviewAndBankTransfer()
    {
        var config = new Dictionary<string, string?>
        {
            ["PlatformFee:Rate"] = "0.10",
            ["Email:SiteUrl"] = "https://tutorhub.local",
            ["ReviewWindowDays"] = "21",
            ["PlatformBankName"] = "Techcombank",
            ["PlatformBankAccountNo"] = "9999888877",
            ["PlatformBankAccountName"] = "LEGACY ACCOUNT"
        };

        using var provider = BuildServices(config).BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();

        provider.GetRequiredService<IOptions<ReviewOptions>>().Value.WindowDays.Should().Be(21);
        var bank = provider.GetRequiredService<IOptions<BankTransferOptions>>().Value;
        bank.BankName.Should().Be("Techcombank");
        bank.AccountNumber.Should().Be("9999888877");
        bank.AccountName.Should().Be("LEGACY ACCOUNT");
    }

    [Theory]
    [InlineData("PlatformFee:Rate", "")]
    [InlineData("Scheduling:MinimumNoticeHours", "999")]
    [InlineData("Withdrawal:MinAmount", "500")]
    [InlineData("Email:SiteUrl", "not-a-url")]
    public void AddApplication_ValidateOnStart_RejectsInvalidConsolidatedOptions(string key, string invalidValue)
    {
        var config = ValidConfig();
        if (string.IsNullOrEmpty(invalidValue))
        {
            config.Remove(key);
        }
        else
        {
            config[key] = invalidValue;
        }

        using var provider = BuildServices(config).BuildServiceProvider();
        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>();
    }
}
