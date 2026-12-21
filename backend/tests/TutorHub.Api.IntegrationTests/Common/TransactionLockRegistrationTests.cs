using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Payments.PayBookingFromWallet;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;

namespace TutorHub.Api.IntegrationTests;

public class TransactionLockRegistrationTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Theory]
    [InlineData(typeof(CreateBookingCommandHandler))]
    [InlineData(typeof(PayBookingFromWalletCommandHandler))]
    [InlineData(typeof(CreateWithdrawalCommandHandler))]
    public void Handler_RequiresPostgresLockRegistration(Type handler)
    {
        var provider = Scope.ServiceProvider;
        Assert.True(provider.GetRequiredService<ITransactionLock>().IsPostgres(Db));
        ActivatorUtilities.CreateInstance(provider, handler);

        using var withoutLock = new ServiceCollection()
            .AddSingleton<IAppDbContext>(Db)
            .AddSingleton(provider.GetRequiredService<TutorHub.Application.Features.Notifications.NotificationService>())
            .AddSingleton(provider.GetRequiredService<IClock>())
            .AddSingleton(provider.GetRequiredService<ICurrentUserService>())
            .AddLogging()
            .AddOptions()
            .AddSingleton(provider.GetRequiredService<IEnrollmentActivationService>())
            .AddTransient(handler)
            .BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() =>
            withoutLock.GetRequiredService(handler));
        Assert.Contains(nameof(ITransactionLock), error.Message);
    }
}
