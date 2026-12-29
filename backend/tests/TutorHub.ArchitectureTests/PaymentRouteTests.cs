using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace TutorHub.ArchitectureTests;

public class PaymentRouteTests
{
    [Fact]
    public void Controllers_ExposeVnPayIpn_WithoutPaymentSimulatorOrIdempotencyOutcome()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddApplicationPart(typeof(Program).Assembly);
        using var provider = services.BuildServiceProvider();

        var routes = provider.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.Select(action => action.AttributeRouteInfo?.Template);

        routes.Should().Contain("api/v1/payments/vnpay/ipn");
        routes.Should().NotContain("api/v1/dev/payments/simulate-ipn");
        routes.Should().NotContain("api/v1/idempotency/outcome");
    }
}
