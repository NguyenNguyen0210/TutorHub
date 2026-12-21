using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Entities;
using TutorHub.Infrastructure.Authentication.Jwt;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.Authentication;

public class AccessTokenTests
{
    private sealed class Clock : IClock
    {
        public DateTime UtcNow { get; } = DateTime.UtcNow;
    }

    [Fact]
    public void IssuedTokenHasFiveMinuteLifetimeAndNoVersionClaim()
    {
        var options = new JwtOptions { Secret = new string('s', 64), Issuer = "tests", Audience = "tests" };
        var service = new JwtService(Options.Create(options), new Clock());
        var user = new User { Id = Guid.NewGuid(), Email = "test@example.invalid", FullName = "Test" };
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(service.GenerateAccessToken(user));
        Assert.Equal(TimeSpan.FromMinutes(5), jwt.ValidTo - jwt.ValidFrom);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == "token_version");
        Assert.Equal(user.Id.ToString(), jwt.Subject);
    }
}
