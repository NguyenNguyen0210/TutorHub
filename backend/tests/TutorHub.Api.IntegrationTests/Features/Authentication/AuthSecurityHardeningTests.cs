using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class AuthSecurityHardeningTests : IntegrationTestBase
{
    public AuthSecurityHardeningTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task ConcurrentRegistrations_WithDifferentEmailCasing_EnforceCaseInsensitiveUniqueIndex()
    {
        var token = Guid.NewGuid().ToString("N");
        var lower = $"casecheck_{token}@example.com";
        var upper = $"CASECHECK_{token}@EXAMPLE.COM";

        async Task<bool> TryRegisterAsync(string email)
        {
            try
            {
                await SendAsync(new RegisterCommand(email, "SecurePass123!", "Test Student", null, UserRole.Student));
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            TryRegisterAsync(lower),
            TryRegisterAsync(upper),
            TryRegisterAsync($"  CaseCheck_{token}@Example.Com  "));

        outcomes.Count(ok => ok).Should().Be(1);
        outcomes.Count(ok => !ok).Should().Be(2);

        var savedUser = await Db.Users.AsNoTracking()
            .SingleAsync(u => u.Email.ToLower() == lower);
        savedUser.Email.Should().Be(lower);

        // Verify PostgreSQL functional index UX_Users_NormalizedEmail rejects direct DB bypass
        Db.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = upper,
            PasswordHash = "$2a$12$hash",
            FullName = "Duplicate",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        pg.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pg.ConstraintName.Should().Be(DbUpdateExceptionExtensions.UsersNormalizedEmailIndex);
    }

    [Fact]
    public async Task RateLimiter_PasswordResetEndpoint_Returns429WithStandardApiResponse()
    {
        using var strictFactory = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RateLimiting:PasswordReset:PermitLimit"] = "2",
                    ["RateLimiting:PasswordReset:WindowSeconds"] = "60"
                });
            });
        });

        using var client = strictFactory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = $"rl1-{Guid.NewGuid():N}@example.com" });
        var second = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = $"rl2-{Guid.NewGuid():N}@example.com" });
        var third = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = $"rl3-{Guid.NewGuid():N}@example.com" });

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        third.Headers.Contains("Retry-After").Should().BeTrue();

        var body = await third.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("success").GetBoolean().Should().BeFalse();
    }
}
