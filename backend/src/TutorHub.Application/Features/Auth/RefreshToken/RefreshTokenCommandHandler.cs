using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.RefreshToken;

public class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, RefreshTokenResponseDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly AuthTokenLifetimeOptions _lifetimes;

    public RefreshTokenCommandHandler(
        IAppDbContext context, IClock clock,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions)
    {
        _context = context;
        _clock = clock;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _lifetimes = lifetimeOptions.Value;
    }

    public async Task<RefreshTokenResponseDto> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // The raw token is never stored, so look the row up by its hash.
        var presentedTokenHash = _refreshTokenHasher.Hash(request.RefreshToken);

        var existingToken = await _context.RefreshTokens
            .Include(r => r.User)
                .ThenInclude(u => u.TutorProfile)
            .Include(r => r.User)
                .ThenInclude(u => u.StudentProfile)
            .FirstOrDefaultAsync(r => r.TokenHash == presentedTokenHash, cancellationToken);

        if (existingToken == null)
        {
            throw new UnauthorizedException("Invalid refresh token.");
        }

        if (existingToken.IsRevoked)
        {
            // Only a previously rotated token represents token reuse (possible theft).
            // LoggedOut, PasswordChanged, AccountDisabled, or an already-handled
            // TokenReuseDetected token must NOT terminate newer legitimate sessions.
            if (existingToken.RevocationReason == RevocationReason.Rotated)
            {
                // Mark this token as handled so replaying it again cannot repeatedly
                // invalidate subsequent legitimate logins.
                existingToken.RevocationReason = RevocationReason.TokenReuseDetected;

                var activeUserTokens = await _context.RefreshTokens
                    .Where(r => r.UserId == existingToken.UserId && r.RevokedAt == null && r.ExpiresAt > now)
                    .ToListAsync(cancellationToken);

                foreach (var token in activeUserTokens)
                {
                    token.Revoke(now, RevocationReason.TokenReuseDetected);
                }

                // Invalidate all active access tokens for this user immediately.
                existingToken.User.TokenVersion++;

                await _context.SaveChangesAsync(cancellationToken);

                throw new UnauthorizedException("Security Alert: Invalid refresh token reuse detected. All active sessions have been terminated.");
            }

            throw new UnauthorizedException("Refresh token has been revoked. Please log in again.");
        }

        if (existingToken.IsExpiredAt(now))
        {
            throw new UnauthorizedException("Refresh token has expired. Please log in again.");
        }

        if (existingToken.User.Status == AccountStatus.Suspended)
        {
            throw new UnauthorizedException("Your account has been suspended. Please contact support.");
        }

        if (existingToken.User.Status == AccountStatus.Banned)
        {
            throw new UnauthorizedException("Your account has been banned.");
        }

        var newAccessToken = _jwtService.GenerateAccessToken(
            existingToken.User,
            existingToken.User.TutorProfile?.Id,
            existingToken.User.StudentProfile?.Id
        );

        var newRawRefreshToken = _jwtService.GenerateRefreshToken();

        // Rotate: revoke the current token (guarded by RevokedAt optimistic concurrency token).
        existingToken.Revoke(now, RevocationReason.Rotated);

        var newRefreshTokenEntity = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = existingToken.UserId,
            TokenHash = _refreshTokenHasher.Hash(newRawRefreshToken),
            ExpiresAt = now.AddDays(_lifetimes.RefreshTokenExpirationDays),
            CreatedAt = now
        };

        _context.RefreshTokens.Add(newRefreshTokenEntity);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new UnauthorizedException("Refresh token has already been used. Please log in again.");
        }

        var expiresAt = now.AddMinutes(_lifetimes.AccessTokenExpirationMinutes);

        return new RefreshTokenResponseDto(
            AccessToken: newAccessToken,
            RefreshToken: newRawRefreshToken,
            ExpiresAt: expiresAt
        );
    }
}
