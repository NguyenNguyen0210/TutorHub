using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using System.Net;

namespace TutorHub.Api.IntegrationTests;

public class StatelessAccessTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task BanAllowsOrdinaryReadUntilExpiryButForbidsSensitiveReadsAndWrites()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(user.Id, user.Role);
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wallets/me")).StatusCode);
        user.Ban();
        await Db.SaveChangesAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/notifications/unread-count")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/wallets/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/auth/change-password", null)).StatusCode);
    }
}
