using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Wallets;

internal static class WalletWithdrawalsServiceCollectionExtensions
{
    internal static void AddWalletWithdrawals(this IServiceCollection services)
    {
        services.AddOptions<WithdrawalOptions>()
            .BindConfiguration(WithdrawalOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
