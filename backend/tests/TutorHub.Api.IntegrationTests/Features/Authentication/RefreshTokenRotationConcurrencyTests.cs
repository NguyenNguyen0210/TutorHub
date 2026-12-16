using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.Logout;
using TutorHub.Application.Features.Auth.RefreshToken;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.BackgroundJobs;

namespace TutorHub.Api.IntegrationTests;

public class RefreshTokenRotationConcurrencyTests : IntegrationTestBase
{
    public RefreshTokenRotationConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task TwoWritersCannotRevokeSameActiveToken()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var token = new RefreshToken
        {
            Id = Guid.NewGuid(), UserId = user.Id,
            TokenHash = $"hash-{Guid.NewGuid():N}",
            CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(1)
        };
        Db.RefreshTokens.Add(token);
        await Db.SaveChangesAsync();

        using var firstScope = Factory.Services.CreateScope();
        using var secondScope = Factory.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<TutorHub.Infrastructure.Persistence.AppDbContext>();
        var firstCopy = await first.RefreshTokens.SingleAsync(t => t.Id == token.Id);
        var secondCopy = await second.RefreshTokens.SingleAsync(t => t.Id == token.Id);
        firstCopy.Revoke(DateTime.UtcNow, RevocationReason.Rotated);
        secondCopy.Revoke(DateTime.UtcNow.AddSeconds(1), RevocationReason.Rotated);

        await first.SaveChangesAsync();
        var losingWrite = () => second.SaveChangesAsync();
        await losingWrite.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task ConcurrentRefreshRequests_OnSameActiveToken_OnlyOneSucceedsWithoutFalsePositiveLockout()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var hasher = Scope.ServiceProvider.GetRequiredService<IRefreshTokenHasher>();
        var rawToken = $"rt-concurrent-{Guid.NewGuid():N}";

        Db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = hasher.Hash(rawToken),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var initialVersion = (await Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion;

        async Task<string?> TryRefreshAsync()
        {
            try
            {
                var res = await SendAsync(new RefreshTokenCommand(rawToken));
                return res.RefreshToken;
            }
            catch (UnauthorizedException)
            {
                return null;
            }
        }

        var results = await Task.WhenAll(TryRefreshAsync(), TryRefreshAsync());

        results.Count(r => r != null).Should().Be(1);
        results.Count(r => r == null).Should().Be(1);

        // If the loser lost on DbUpdateConcurrencyException (concurrent race), no mass revocation occurred.
        // If the loser arrived after commit and saw Rotated, reuse detection legitimately bumped TokenVersion.
        var winningRefresh = results.Single(r => r != null)!;
        var winningRow = await Db.RefreshTokens.AsNoTracking()
            .SingleAsync(r => r.TokenHash == hasher.Hash(winningRefresh));
        var finalVersion = (await Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion;

        if (finalVersion == initialVersion)
        {
            winningRow.RevokedAt.Should().BeNull();
        }
        else
        {
            finalVersion.Should().Be(initialVersion + 1);
            winningRow.RevocationReason.Should().Be(RevocationReason.TokenReuseDetected);
        }
    }

    [Fact]
    public async Task ReplayingRotatedToken_TerminatesSessionsOnce_AndSubsequentReplaysDoNotKillNewLogin()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var hasher = Scope.ServiceProvider.GetRequiredService<IRefreshTokenHasher>();

        var rawInitial = $"rt-initial-{Guid.NewGuid():N}";
        Db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = hasher.Hash(rawInitial),
            CreatedAt = DateTime.UtcNow.AddMinutes(-5),
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // 1. Legitimate rotation
        var rotated = await SendAsync(new RefreshTokenCommand(rawInitial));
        var oldRow = await Db.RefreshTokens.AsNoTracking().SingleAsync(r => r.TokenHash == hasher.Hash(rawInitial));
        oldRow.RevocationReason.Should().Be(RevocationReason.Rotated);
        var versionBeforeReplay = (await Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion;

        // 2. First replay of the already-rotated token -> revokes active session + increments TokenVersion
        var firstReplay = () => SendAsync(new RefreshTokenCommand(rawInitial));
        var firstEx = await firstReplay.Should().ThrowAsync<UnauthorizedException>();
        firstEx.Which.Errors.Should().ContainMatch("*Security Alert*");

        var versionAfterReplay = (await Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion;
        versionAfterReplay.Should().Be(versionBeforeReplay + 1);

        var rotatedChild = await Db.RefreshTokens.AsNoTracking().SingleAsync(r => r.TokenHash == hasher.Hash(rotated.RefreshToken));
        rotatedChild.RevokedAt.Should().NotBeNull();
        rotatedChild.RevocationReason.Should().Be(RevocationReason.TokenReuseDetected);

        // 3. User signs back in cleanly (new valid refresh token)
        var rawNewLogin = $"rt-newlogin-{Guid.NewGuid():N}";
        Db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = hasher.Hash(rawNewLogin),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // 4. Attacker replays the same old token again -> rejected, but MUST NOT kill the new login or bump TokenVersion
        var secondReplay = () => SendAsync(new RefreshTokenCommand(rawInitial));
        var secondEx = await secondReplay.Should().ThrowAsync<UnauthorizedException>();
        secondEx.Which.Errors.Should().ContainMatch("*revoked*");

        var versionAfterSecondReplay = (await Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion;
        versionAfterSecondReplay.Should().Be(versionAfterReplay);

        var newLoginRow = await Db.RefreshTokens.AsNoTracking().SingleAsync(r => r.TokenHash == hasher.Hash(rawNewLogin));
        newLoginRow.RevokedAt.Should().BeNull();
    }

    [Fact]
    public async Task LogoutSingleDevice_DoesNotAffectOtherDevice_AndReplayingLoggedOutTokenKeepsOtherDeviceAlive()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var hasher = Scope.ServiceProvider.GetRequiredService<IRefreshTokenHasher>();

        var deviceA = $"rt-devA-{Guid.NewGuid():N}";
        var deviceB = $"rt-devB-{Guid.NewGuid():N}";

        Db.RefreshTokens.AddRange(
            new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TokenHash = hasher.Hash(deviceA),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(7)
            },
            new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TokenHash = hasher.Hash(deviceB),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(7)
            });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // Logout Device A
        (await SendAsync(new LogoutCommand(deviceA))).Should().BeTrue();
        var deviceARow = await Db.RefreshTokens.AsNoTracking().SingleAsync(r => r.TokenHash == hasher.Hash(deviceA));
        deviceARow.RevocationReason.Should().Be(RevocationReason.LoggedOut);

        // Replaying logged-out Device A token must NOT revoke Device B
        var replayLoggedOut = () => SendAsync(new RefreshTokenCommand(deviceA));
        await replayLoggedOut.Should().ThrowAsync<UnauthorizedException>();

        // Device B still refreshes cleanly
        var refreshedB = await SendAsync(new RefreshTokenCommand(deviceB));
        refreshedB.RefreshToken.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task RefreshTokenCleanupJob_PurgesOnlyLongExpiredTokens_PreservesActiveAndRecentRotatedTokens()
    {
        var (user, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var now = DateTime.UtcNow;

        var longExpired = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = $"cleanup-old-{Guid.NewGuid():N}"[..40],
            CreatedAt = now.AddDays(-20),
            ExpiresAt = now.AddDays(-10) // Past 7-day retention -> MUST be purged
        };
        longExpired.Revoke(now.AddDays(-15), RevocationReason.Rotated);

        var recentlyExpired = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = $"cleanup-recent-{Guid.NewGuid():N}"[..40],
            CreatedAt = now.AddDays(-9),
            ExpiresAt = now.AddDays(-2) // Within 7-day retention -> MUST be kept for replay detection
        };
        recentlyExpired.Revoke(now.AddDays(-4), RevocationReason.Rotated);

        var recentlyRotatedActiveWindow = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = $"cleanup-rotated-{Guid.NewGuid():N}"[..40],
            CreatedAt = now.AddHours(-1),
            ExpiresAt = now.AddDays(6) // Not expired -> MUST be kept for replay detection
        };
        recentlyRotatedActiveWindow.Revoke(now.AddMinutes(-10), RevocationReason.Rotated);

        var active = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = $"cleanup-active-{Guid.NewGuid():N}"[..40],
            CreatedAt = now,
            ExpiresAt = now.AddDays(7) // Active -> MUST be kept
        };

        Db.RefreshTokens.AddRange(longExpired, recentlyExpired, recentlyRotatedActiveWindow, active);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var job = new RefreshTokenCleanupJob(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<RefreshTokenCleanupJob>.Instance);

        var purged = await job.PurgeExpiredTokensAsync(CancellationToken.None);
        purged.Should().BeGreaterThanOrEqualTo(1);

        var remainingIds = await Db.RefreshTokens.AsNoTracking()
            .Where(r => r.UserId == user.Id)
            .Select(r => r.Id)
            .ToListAsync();

        remainingIds.Should().NotContain(longExpired.Id);
        remainingIds.Should().Contain(recentlyExpired.Id);
        remainingIds.Should().Contain(recentlyRotatedActiveWindow.Id);
        remainingIds.Should().Contain(active.Id);
    }
}
