using Microsoft.Extensions.Options;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Common;

/// <summary>
/// Issues access and refresh tokens for an authenticated user, stages the hashed
/// refresh token on the scoped <see cref="IAppDbContext"/>, and maps <see cref="AuthResponseDto"/>.
/// Callers remain responsible for <c>SaveChangesAsync</c> and transaction commits.
/// </summary>
public sealed class AuthSessionService
{
    private readonly IAppDbContext _context;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly AuthTokenLifetimeOptions _lifetimes;

    public AuthSessionService(
        IAppDbContext context,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions)
    {
        _context = context;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _lifetimes = lifetimeOptions.Value;
    }

    public AuthResponseDto CreateSession(User user, DateTime now)
    {
        var tokens = IssueTokens(user, now);
        var idProfile = user.Role == UserRole.Tutor ? user.TutorProfile?.Id : user.StudentProfile?.Id;
        var userDto = new UserDto(
            user.Id,
            user.Email,
            user.FullName,
            user.Phone,
            user.Role.ToString(),
            user.AvatarUrl,
            idProfile);

        return new AuthResponseDto(
            AccessToken: tokens.AccessToken,
            RefreshToken: tokens.RefreshToken,
            TokenType: "Bearer",
            ExpiresIn: _lifetimes.AccessTokenExpirationMinutes * 60,
            User: userDto);
    }

    public RefreshTokenResponseDto IssueTokens(User user, DateTime now)
    {
        var accessToken = _jwtService.GenerateAccessToken(user, user.TutorProfile?.Id, user.StudentProfile?.Id);
        var rawRefreshToken = _jwtService.GenerateRefreshToken();

        _context.RefreshTokens.Add(new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _refreshTokenHasher.Hash(rawRefreshToken),
            ExpiresAt = now.AddDays(_lifetimes.RefreshTokenExpirationDays),
            CreatedAt = now
        });

        return new RefreshTokenResponseDto(
            AccessToken: accessToken,
            RefreshToken: rawRefreshToken,
            ExpiresAt: now.AddMinutes(_lifetimes.AccessTokenExpirationMinutes));
    }
}
