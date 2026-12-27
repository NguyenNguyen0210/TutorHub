using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Payments.VnPay;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Payments.VnPay;

internal static class VnPayServiceCollectionExtensions
{
    internal static void AddVnPayPayments(this IServiceCollection services)
    {
        services.AddOptions<VnPayOptions>()
            .BindConfiguration(VnPayOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<IPaymentGateway, VnPayPaymentGateway>();
    }
}
